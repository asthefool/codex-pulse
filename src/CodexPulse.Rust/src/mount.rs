use std::mem::ManuallyDrop;
use std::path::Path;
use std::time::{Duration, Instant};

use windows::core::{Interface, Result as WindowsResult};
use windows::Win32::Foundation::HWND as ComHwnd;
use windows::Win32::System::Com::{
    CoCreateInstance, CoInitializeEx, CoUninitialize, CLSCTX_INPROC_SERVER, COINIT_MULTITHREADED,
};
use windows::Win32::System::Variant::{VARIANT, VARIANT_0, VARIANT_0_0, VARIANT_0_0_0, VT_I4};
use windows::Win32::UI::Accessibility::*;
use windows_sys::Win32::Foundation::{CloseHandle, HWND, POINT, RECT};
use windows_sys::Win32::Graphics::Gdi::ClientToScreen;
use windows_sys::Win32::System::Threading::{
    OpenProcess, QueryFullProcessImageNameW, PROCESS_QUERY_LIMITED_INFORMATION,
};
use windows_sys::Win32::UI::HiDpi::{
    GetDpiForWindow, SetThreadDpiAwarenessContext, DPI_AWARENESS_CONTEXT,
    DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    GetClassNameW, GetClientRect, GetForegroundWindow, GetWindowThreadProcessId, IsIconic,
    IsWindowVisible,
};

const STABLE_FOR: Duration = Duration::from_millis(1_500);
const RESIZE_FOR: Duration = Duration::from_millis(900);

#[derive(Clone, Copy)]
pub struct HostPlacement {
    pub hwnd: isize,
    pub pid: u32,
    pub dpi: u32,
    measured: Instant,
    local: RECT,
    frame: HostFrame,
}

impl HostPlacement {
    /// Cheap Win32 check for the UI thread, including when the UIA worker is blocked.
    pub fn current_rect(&self) -> Option<RECT> {
        let _dpi = DpiContext::physical();
        let frame = foreground_frame(self.hwnd as HWND)?;
        self.rect_for_frame(frame, Instant::now(), false)
    }

    /// An already open detail window can briefly keep its bottom-right anchor
    /// during resize. The strip must still wait for a new measured slot.
    pub fn detail_rect_on_resize(&self) -> Option<RECT> {
        let _dpi = DpiContext::physical();
        let frame = foreground_frame(self.hwnd as HWND)?;
        self.rect_for_frame(frame, Instant::now(), true)
    }

    fn rect_for_frame(&self, frame: HostFrame, now: Instant, resizing: bool) -> Option<RECT> {
        if self.dpi != frame.dpi || self.pid != frame.pid {
            return None;
        }
        let dx = frame.width - self.frame.width;
        let dy = frame.height - self.frame.height;
        let same = dx.abs() <= 1 && dy.abs() <= 1;
        if resizing {
            if same || now.saturating_duration_since(self.measured) > RESIZE_FOR {
                return None;
            }
            Some(offset(self.local, frame.x + dx, frame.y + dy))
        } else {
            (same && now.saturating_duration_since(self.measured) <= STABLE_FOR)
                .then(|| offset(self.local, frame.x, frame.y))
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
struct HostFrame {
    pid: u32,
    x: i32,
    y: i32,
    width: i32,
    height: i32,
    dpi: u32,
}

fn foreground_frame(hwnd: HWND) -> Option<HostFrame> {
    if hwnd.is_null() {
        return None;
    }
    let mut rect = RECT::default();
    let mut origin = POINT::default();
    let mut pid = 0;
    let dpi = unsafe {
        if GetForegroundWindow() != hwnd
            || IsIconic(hwnd) != 0
            || IsWindowVisible(hwnd) == 0
            || GetClientRect(hwnd, &mut rect) == 0
            || ClientToScreen(hwnd, &mut origin) == 0
            || GetWindowThreadProcessId(hwnd, &mut pid) == 0
        {
            return None;
        }
        GetDpiForWindow(hwnd)
    };
    (dpi != 0 && pid != 0 && rect.right > 0 && rect.bottom > 0).then_some(HostFrame {
        pid,
        x: origin.x,
        y: origin.y,
        width: rect.right,
        height: rect.bottom,
        dpi,
    })
}

fn offset(rect: RECT, dx: i32, dy: i32) -> RECT {
    RECT {
        left: rect.left + dx,
        top: rect.top + dy,
        right: rect.right + dx,
        bottom: rect.bottom + dy,
    }
}

fn is_codex_image(path: &Path) -> bool {
    let Some(name) = path.file_name().and_then(|p| p.to_str()) else {
        return false;
    };
    name.eq_ignore_ascii_case("Codex.exe")
        || name.eq_ignore_ascii_case("ChatGPT.exe")
            && path.ancestors().skip(1).any(|dir| {
                dir.file_name()
                    .and_then(|p| p.to_str())
                    .is_some_and(|part| {
                        part.eq_ignore_ascii_case("Codex")
                            || part.to_ascii_lowercase().starts_with("openai.codex_")
                    })
            })
}

fn is_codex_window(hwnd: HWND, pid: u32) -> bool {
    let mut class = [0; 128];
    let size = unsafe { GetClassNameW(hwnd, class.as_mut_ptr(), class.len() as i32) };
    if size <= 0
        || !String::from_utf16_lossy(&class[..size as usize]).starts_with("Chrome_WidgetWin_")
    {
        return false;
    }
    let process = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid) };
    if process.is_null() {
        return false;
    }
    let mut buffer = vec![0; 32_768];
    let mut size = buffer.len() as u32;
    let success = unsafe {
        let result = QueryFullProcessImageNameW(process, 0, buffer.as_mut_ptr(), &mut size);
        CloseHandle(process);
        result != 0
    };
    success
        && is_codex_image(Path::new(&String::from_utf16_lossy(
            &buffer[..size as usize],
        )))
}

struct DpiContext(DPI_AWARENESS_CONTEXT);

impl DpiContext {
    fn physical() -> Self {
        Self(unsafe { SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) })
    }
}

impl Drop for DpiContext {
    fn drop(&mut self) {
        if !self.0.is_null() {
            unsafe { SetThreadDpiAwarenessContext(self.0) };
        }
    }
}

struct Apartment;

impl Apartment {
    fn enter() -> WindowsResult<Self> {
        unsafe { CoInitializeEx(None, COINIT_MULTITHREADED).ok()? };
        Ok(Self)
    }
}

impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe { CoUninitialize() }
    }
}

struct Automation {
    body: Option<IUIAutomationElement>,
    uia: IUIAutomation,
    walker: IUIAutomationTreeWalker,
    edits: IUIAutomationCondition,
    tools: IUIAutomationCondition,
    bounds_cache: IUIAutomationCacheRequest,
    _apartment: Apartment,
}

fn control_type(
    uia: &IUIAutomation,
    kind: UIA_CONTROLTYPE_ID,
) -> WindowsResult<IUIAutomationCondition> {
    let value = VARIANT {
        Anonymous: VARIANT_0 {
            Anonymous: ManuallyDrop::new(VARIANT_0_0 {
                vt: VT_I4,
                Anonymous: VARIANT_0_0_0 { lVal: kind.0 },
                ..Default::default()
            }),
        },
    };
    unsafe { uia.CreatePropertyCondition(UIA_ControlTypePropertyId, &value) }
}

impl Automation {
    fn new() -> WindowsResult<Self> {
        let apartment = Apartment::enter()?;
        unsafe {
            let uia: IUIAutomation = CoCreateInstance(&CUIAutomation, None, CLSCTX_INPROC_SERVER)?;
            if let Ok(uia2) = uia.cast::<IUIAutomation2>() {
                let _ = uia2.SetAutoSetFocus(false);
                let _ = uia2.SetConnectionTimeout(400);
                let _ = uia2.SetTransactionTimeout(500);
            }
            let edits = control_type(&uia, UIA_EditControlTypeId)?;
            let kinds = [
                UIA_ButtonControlTypeId,
                UIA_ImageControlTypeId,
                UIA_ComboBoxControlTypeId,
                UIA_CheckBoxControlTypeId,
            ];
            let conditions: Vec<_> = kinds
                .into_iter()
                .map(|kind| control_type(&uia, kind).map(Some))
                .collect::<WindowsResult<_>>()?;
            let tools = uia.CreateOrConditionFromNativeArray(&conditions)?;
            let walker = uia.RawViewWalker()?;
            let bounds_cache = uia.CreateCacheRequest()?;
            bounds_cache.AddProperty(UIA_BoundingRectanglePropertyId)?;
            bounds_cache.SetTreeScope(TreeScope_Element)?;
            bounds_cache.SetAutomationElementMode(AutomationElementMode_None)?;
            Ok(Self {
                body: None,
                uia,
                walker,
                edits,
                tools,
                bounds_cache,
                _apartment: apartment,
            })
        }
    }

    fn find_body(&self, hwnd: HWND) -> WindowsResult<Option<IUIAutomationElement>> {
        unsafe {
            let root = self.uia.ElementFromHandle(ComHwnd(hwnd))?;
            let edits = root.FindAll(TreeScope_Descendants, &self.edits)?;
            for index in (0..edits.Length()?).rev() {
                let mut node = edits.GetElement(index)?;
                if !node
                    .CurrentClassName()?
                    .to_string()
                    .starts_with("ProseMirror")
                    || node.CurrentIsOffscreen()?.as_bool()
                {
                    continue;
                }
                for _ in 0..5 {
                    let Ok(parent) = self.walker.GetParentElement(&node) else {
                        break;
                    };
                    if parent
                        .CurrentClassName()?
                        .to_string()
                        .contains("ComposerLayoutBody")
                    {
                        return Ok(Some(parent));
                    }
                    node = parent;
                }
            }
            Ok(None)
        }
    }

    fn measure(&mut self, hwnd: HWND, frame: HostFrame) -> Option<RECT> {
        let result = self.measure_inner(hwnd, frame).ok().flatten();
        if result.is_none() {
            self.body = None;
        }
        result
    }

    fn measure_inner(&mut self, hwnd: HWND, frame: HostFrame) -> WindowsResult<Option<RECT>> {
        if self.body.is_none() {
            self.body = self.find_body(hwnd)?;
        }
        let Some(body) = self.body.as_ref() else {
            return Ok(None);
        };
        unsafe {
            if body.CurrentIsOffscreen()?.as_bool() {
                return Ok(None);
            }
            let rect = |r: windows::Win32::Foundation::RECT| {
                offset(
                    RECT {
                        left: r.left,
                        top: r.top,
                        right: r.right,
                        bottom: r.bottom,
                    },
                    -frame.x,
                    -frame.y,
                )
            };
            let bounds = rect(body.CurrentBoundingRectangle()?);
            let tree =
                body.FindAllBuildCache(TreeScope_Descendants, &self.tools, &self.bounds_cache)?;
            let mut controls = Vec::new();
            for index in 0..tree.Length()? {
                let bounds = tree.GetElement(index)?.CachedBoundingRectangle()?;
                if bounds.right > bounds.left && bounds.bottom > bounds.top {
                    controls.push(rect(bounds));
                }
            }
            Ok(locate(bounds, &mut controls, frame))
        }
    }
}

/// ComposerLayoutBody 常见结构是左侧工具和靠右的执行按钮。选择该行中
/// 足够大的真实空隙，给两边按钮留白，不读取输入框文字或推测底边位置。
fn locate(bounds: RECT, controls: &mut [RECT], frame: HostFrame) -> Option<RECT> {
    let scale = f64::from(frame.dpi) / 96.0;
    let px = |dip: f64| dip * scale;
    let width = f64::from(bounds.right - bounds.left);
    if bounds.bottom <= bounds.top
        || width < px(160.0)
        || bounds.bottom > frame.height + 4
        || bounds.left < 0
        || bounds.right > frame.width + 5
    {
        return None;
    }
    let within = |r: &RECT| r.left >= bounds.left - 1 && r.right <= bounds.right + 1;
    let size = |r: &RECT| (f64::from(r.right - r.left), f64::from(r.bottom - r.top));
    let center = |r: &RECT| (f64::from(r.bottom) + f64::from(r.top)) / 2.0;
    controls.sort_unstable_by_key(|r| (r.left, r.right));
    let mut buttons = controls.iter().filter(|r| {
        let (w, h) = size(r);
        within(r)
            && w >= px(15.0)
            && h >= px(18.0)
            && h < px(45.0)
            && r.bottom <= bounds.bottom + 3
            && f64::from(bounds.bottom - r.bottom) < px(22.0)
    });
    buttons.next()?;
    let cy = center(buttons.next_back()?);
    let row = controls.iter().filter(|r| {
        let (w, h) = size(r);
        within(r) && w > px(5.0) && h > px(5.0) && (center(r) - cy).abs() < px(6.0)
    });
    let mut end = f64::from(bounds.left) + px(10.0);
    let (mut best, mut left, mut right) = (0.0, 0.0, 0.0);
    for r in row {
        let start = f64::from(r.left);
        let gap = start - end;
        if gap > best && start > f64::from(bounds.left) + 0.4 * width {
            (best, left, right) = (gap, end, start);
        }
        end = end.max(f64::from(r.right));
    }
    if best < px(50.0) {
        return None;
    }
    let right = (right - px(6.0)).floor() as i32;
    let left = ((left + px(9.0)).ceil() as i32).max(right - px(264.0).round() as i32);
    let height = px(25.0).round() as i32;
    let top = cy.round() as i32 - (height + 1) / 2;
    (left < right && top >= 0 && top + height <= frame.height).then_some(RECT {
        left,
        top,
        right,
        bottom: top + height,
    })
}

#[derive(Default)]
pub struct Locator {
    host: Option<(isize, u32, bool)>,
    last: Option<HostPlacement>,
    automation: Option<Automation>,
}

impl Locator {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn poll(&mut self) -> Option<HostPlacement> {
        let _dpi = DpiContext::physical();
        let hwnd = unsafe { GetForegroundWindow() };
        let Some(before) = foreground_frame(hwnd) else {
            self.reset();
            return None;
        };
        if self
            .host
            .is_none_or(|(last, pid, _)| last != hwnd as isize || before.pid != pid)
        {
            self.reset();
            self.host = Some((hwnd as isize, before.pid, is_codex_window(hwnd, before.pid)));
        }
        if !self.host.is_some_and(|(_, _, verified)| verified) {
            return None;
        }
        if self.automation.is_none() {
            self.automation = Automation::new().ok();
        }
        let measurement = self.automation.as_mut()?.measure(hwnd, before);
        let Some(after) = foreground_frame(hwnd) else {
            self.reset();
            return None;
        };
        if after.pid != before.pid {
            self.reset();
            return None;
        }
        let now = Instant::now();
        if let Some(local) = measurement.filter(|_| before == after) {
            let place = HostPlacement {
                hwnd: hwnd as isize,
                pid: after.pid,
                dpi: after.dpi,
                measured: now,
                local,
                frame: after,
            };
            self.last = Some(place);
            return Some(place);
        }
        let previous = self.last?;
        previous.rect_for_frame(after, now, false)?;
        Some(previous)
    }

    fn reset(&mut self) {
        self.host = None;
        self.last = None;
        if let Some(automation) = &mut self.automation {
            automation.body = None;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn rect(left: i32, top: i32, right: i32, bottom: i32) -> RECT {
        RECT {
            left,
            top,
            right,
            bottom,
        }
    }

    fn coordinates(r: RECT) -> (i32, i32, i32, i32) {
        (r.left, r.top, r.right, r.bottom)
    }

    fn frame() -> HostFrame {
        HostFrame {
            pid: 123,
            x: -500,
            y: 300,
            width: 900,
            height: 700,
            dpi: 96,
        }
    }

    fn placement(now: Instant) -> HostPlacement {
        let frame = frame();
        let local = rect(100, 555, 320, 580);
        HostPlacement {
            hwnd: 1,
            pid: frame.pid,
            dpi: frame.dpi,
            measured: now,
            local,
            frame,
        }
    }

    #[test]
    fn uia_client_can_initialize_geometry_queries() {
        let result = std::thread::spawn(|| Automation::new().map(|_| ()));
        assert!(result.join().unwrap().is_ok());
    }

    #[test]
    fn codex_window_image_distinguishes_chatgpt_package() {
        assert!(is_codex_image(Path::new(r"C:\app\Codex.exe")));
        assert!(is_codex_image(Path::new(
            r"C:\Apps\OpenAI.Codex_x64__id\app\ChatGPT.exe"
        )));
        assert!(!is_codex_image(Path::new(
            r"C:\Apps\OpenAI.ChatGPT_x64__id\app\ChatGPT.exe"
        )));
        assert!(!is_codex_image(Path::new(r"C:\Apps\Codex\chrome.exe")));
    }

    #[test]
    fn measured_composer_gap_avoids_adjacent_buttons_at_multiple_dpi() {
        for dpi in [96, 120, 144, 192] {
            let s = |n| n * dpi as i32 / 96;
            let r = |l, t, right, b| rect(s(l), s(t), s(right), s(b));
            let frame = HostFrame {
                width: s(900),
                height: s(700),
                dpi,
                ..frame()
            };
            let bounds = r(80, 490, 820, 665);
            let mut controls = [
                r(94, 630, 124, 657),
                r(146, 630, 225, 657),
                r(660, 630, 720, 657),
                r(750, 630, 790, 657),
                r(250, 580, 560, 613),
            ];
            let slot = locate(bounds, &mut controls, frame).unwrap();
            assert!(slot.left > s(225) && slot.right < s(660));
            assert!((slot.bottom - slot.top - s(25)).abs() <= 1);
            assert!(locate(bounds, &mut [r(94, 630, 124, 657)], frame).is_none());
        }
    }

    #[test]
    fn missing_measurements_expire_from_actual_measurement_time() {
        let now = Instant::now();
        let old = placement(now);
        let frame = HostFrame {
            x: 500,
            y: -200,
            height: old.frame.height + 1,
            ..old.frame
        };
        for elapsed in [610, 1350, 1500] {
            let rect = old
                .rect_for_frame(frame, now + Duration::from_millis(elapsed), false)
                .unwrap();
            assert_eq!(coordinates(rect), (600, 355, 820, 380));
        }
        assert!(old
            .rect_for_frame(frame, now + Duration::from_millis(1501), false)
            .is_none());
        assert!(old
            .rect_for_frame(HostFrame { dpi: 120, ..frame }, now, false)
            .is_none());
        assert!(old
            .rect_for_frame(HostFrame { pid: 456, ..frame }, now, false)
            .is_none());
    }

    #[test]
    fn resized_host_may_keep_detail_only_for_900ms() {
        let now = Instant::now();
        let old = placement(now);
        let frame = HostFrame {
            width: old.frame.width + 45,
            height: old.frame.height + 30,
            ..old.frame
        };
        assert!(old.rect_for_frame(frame, now, false).is_none());
        let detail = old
            .rect_for_frame(frame, now + Duration::from_millis(900), true)
            .unwrap();
        assert_eq!(coordinates(detail), (-355, 885, -135, 910));
        assert!(old
            .rect_for_frame(frame, now + Duration::from_millis(901), true)
            .is_none());
        assert!(old
            .rect_for_frame(HostFrame { dpi: 120, ..frame }, now, true)
            .is_none());
        assert!(old.rect_for_frame(old.frame, now, true).is_none());
    }
}
