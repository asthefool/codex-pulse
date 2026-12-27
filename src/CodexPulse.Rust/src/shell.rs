use crate::model::{Action, Hit, Snapshot, Tab, UiState};
use crate::{catalog, mount, paint, reader::Reader, Options, Source};
use std::cell::RefCell;
use std::path::PathBuf;
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::Duration;
use windows_sys::Win32::Foundation::{
    HWND, INVALID_HANDLE_VALUE, LPARAM, LRESULT, POINT, RECT, WPARAM,
};
use windows_sys::Win32::Graphics::{Dwm::*, Gdi::*};
use windows_sys::Win32::System::Console::{
    AttachConsole, GetStdHandle, ATTACH_PARENT_PROCESS, STD_ERROR_HANDLE,
};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::HiDpi::*;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::*;
use windows_sys::Win32::UI::Shell::*;
use windows_sys::Win32::UI::WindowsAndMessaging::*;

mod details;
mod motion;
mod press;
use motion::{Effect, Motion, FRAME_TIMER};

const TITLE: &str = "Codex Pulse · Rust";
const WINDOW_CLASS: &str = "CodexPulse.Rust.Dashboard.1";
const WM_MOUSELEAVE: u32 = 0x02A3;
const TIMER: usize = 1;
const TRAY_MESSAGE: u32 = WM_APP + 1;
const TRAY_KEYSELECT: u32 = NIN_SELECT | 1;
const MAIN_STYLE: WINDOW_STYLE = WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN;
const ATTACH_STYLE: WINDOW_EX_STYLE = WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
const WAITING: &str = "正在等待会话数据…";

type Pending<T> = Arc<Mutex<Option<T>>>;
type ReaderUpdate = (Option<u64>, Result<Snapshot, String>);

thread_local! {
    static WINDOW: RefCell<Option<Dashboard>> = const { RefCell::new(None) };
}

fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain([0]).collect()
}

fn scale(dip: i32, dpi: u32) -> i32 {
    (i64::from(dip) * i64::from(dpi) / 96) as i32
}

fn app_error(operation: &str) -> String {
    format!("{operation}: {}", std::io::Error::last_os_error())
}

pub fn attach_console() -> bool {
    unsafe { AttachConsole(ATTACH_PARENT_PROCESS) != 0 }
}

pub fn report_error(error: &str) {
    let stderr = unsafe { GetStdHandle(STD_ERROR_HANDLE) };
    if (!stderr.is_null() && stderr != INVALID_HANDLE_VALUE) || attach_console() {
        eprintln!("{error}");
    } else {
        unsafe {
            MessageBoxW(
                null_mut(),
                wide(error).as_ptr(),
                wide(TITLE).as_ptr(),
                MB_OK | MB_ICONERROR,
            );
        }
    }
}

fn put<T>(pending: &Pending<T>, value: T) {
    if let Ok(mut slot) = pending.lock() {
        *slot = Some(value);
    }
}

fn take<T>(pending: &Pending<T>) -> Option<T> {
    pending.try_lock().ok()?.take()
}

struct Workers {
    stop: Arc<AtomicBool>,
    following: Arc<AtomicBool>,
    standalone: Arc<AtomicBool>,
    route: Arc<AtomicU64>,
    snapshots: Pending<ReaderUpdate>,
    placements: Pending<Option<mount::HostPlacement>>,
    selection: Pending<Option<String>>,
}

impl Workers {
    // 低 32 位是进程号，高 32 位区分同一进程的前后两次订阅。
    // 跟随暂停和独立读取都使用 PID 0，但后者必须触发一次新订阅。
    fn subscribe(&self, pid: u32, attached: bool) -> bool {
        let route = self.route.load(Ordering::Relaxed);
        if attached && pid == route as u32 {
            return false;
        }
        let next = (route.wrapping_add(1 << 32) & 0xffff_ffff_0000_0000) | u64::from(pid);
        self.route.store(next, Ordering::Release);
        true
    }

    fn new(source: Source, attach: bool) -> Self {
        let state = Self {
            stop: Arc::new(AtomicBool::new(false)),
            following: Arc::new(AtomicBool::new(attach)),
            standalone: Arc::new(AtomicBool::new(matches!(source, Source::Local))),
            route: Arc::new(AtomicU64::new(0)),
            snapshots: Arc::new(Mutex::new(None)),
            placements: Arc::new(Mutex::new(None)),
            selection: Arc::new(Mutex::new(None)),
        };
        if !matches!(source, Source::Demo) {
            let stop = state.stop.clone();
            let following = state.following.clone();
            let standalone = state.standalone.clone();
            let route_state = state.route.clone();
            let inbox = state.snapshots.clone();
            let selection = state.selection.clone();
            thread::spawn(move || {
                let follow_only = matches!(source, Source::Follow);
                let local = follow_only || matches!(source, Source::Local);
                let mut reader = match source {
                    Source::File(path) => Reader::new(path),
                    Source::Local | Source::Follow => {
                        let configured = std::env::var("CODEX_HOME").ok();
                        let home = catalog::data_home(configured.as_deref());
                        let local_data = std::env::var_os("LOCALAPPDATA").map(PathBuf::from);
                        let (home, local_data) = match (home, local_data) {
                            (Ok(home), Some(local_data)) if local_data.is_absolute() => {
                                (home, local_data)
                            }
                            (Err(error), _) => {
                                put(&inbox, (None, Err(error.to_string())));
                                return;
                            }
                            _ => {
                                put(&inbox, (None, Err("无法确定本机数据目录".into())));
                                return;
                            }
                        };
                        Reader::local(home, local_data)
                    }
                    Source::Demo => return,
                };
                let mut last_route = 0;
                loop {
                    if stop.load(Ordering::Acquire) {
                        break;
                    }
                    let follows_host = local && following.load(Ordering::Acquire);
                    if follow_only && !follows_host && !standalone.load(Ordering::Acquire) {
                        break;
                    }
                    let route = route_state.load(Ordering::Acquire);
                    let pid = route as u32;
                    if follows_host && pid == 0 {
                        thread::sleep(Duration::from_millis(120));
                        continue;
                    }
                    if local && route != last_route {
                        if follows_host {
                            reader.set_process(pid);
                        } else {
                            reader.set_standalone();
                        }
                        last_route = route;
                    }
                    if let Some(session) = take(&selection) {
                        reader.set_selection(session);
                    }
                    let origin = local.then_some(route);
                    match reader.poll() {
                        Ok(Some(snapshot)) => put(&inbox, (origin, Ok(snapshot))),
                        Ok(None) => {}
                        Err(error) => put(&inbox, (origin, Err(error))),
                    }
                    thread::sleep(Duration::from_millis(if reader.loading() {
                        25
                    } else {
                        350
                    }));
                }
            });
        }
        if attach {
            let stop = state.stop.clone();
            let following = state.following.clone();
            let inbox = state.placements.clone();
            thread::spawn(move || {
                let mut locator = mount::Locator::new();
                while !stop.load(Ordering::Acquire) && following.load(Ordering::Acquire) {
                    put(&inbox, locator.poll());
                    thread::sleep(Duration::from_millis(120));
                }
            });
        }
        state
    }
}

impl Drop for Workers {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
    }
}

struct Dashboard {
    hwnd: HWND,
    strip: HWND,
    data: Snapshot,
    ui: UiState,
    hits: Vec<Hit>,
    workers: Workers,
    attach: bool,
    local: bool,
    follow_only: bool,
    tray: Option<TrayIcon>,
    taskbar_created: u32,
    press: Option<press::Press>,
    strip_down: bool,
    details: details::Details,
    last_host: Option<mount::HostPlacement>,
    detail_dpi: u32,
    demo: bool,
    wheel: i32,
    buffer: Buffer,
    strip_buffer: Buffer,
    motion: Motion,
}

struct TrayIcon(NOTIFYICONDATAW);

impl TrayIcon {
    unsafe fn add(hwnd: HWND, icon: HICON) -> Option<Self> {
        unsafe {
            let mut tooltip = [0; 128];
            let tip = wide("Codex Pulse Rust · 右键查看跟随选项");
            tooltip[..tip.len()].copy_from_slice(&tip);
            let mut data = NOTIFYICONDATAW {
                cbSize: std::mem::size_of::<NOTIFYICONDATAW>() as u32,
                hWnd: hwnd,
                uID: 1,
                uFlags: NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP,
                uCallbackMessage: TRAY_MESSAGE,
                hIcon: icon,
                szTip: tooltip,
                ..Default::default()
            };
            if Shell_NotifyIconW(NIM_ADD, &data) == 0 {
                return None;
            }
            data.Anonymous.uVersion = NOTIFYICON_VERSION_4;
            Shell_NotifyIconW(NIM_SETVERSION, &data);
            Some(Self(data))
        }
    }
}

impl Drop for TrayIcon {
    fn drop(&mut self) {
        unsafe {
            Shell_NotifyIconW(NIM_DELETE, &self.0);
        }
    }
}

// 内存 DC 与位图在同一尺寸下复用。更新窗口只执行一次 BitBlt。
#[derive(Default)]
struct Buffer {
    dc: HDC,
    bitmap: HBITMAP,
    previous: HGDIOBJ,
    width: i32,
    height: i32,
}

impl Buffer {
    unsafe fn prepare(&mut self, target: HDC, width: i32, height: i32) -> HDC {
        unsafe {
            if self.width == width && self.height == height && !self.dc.is_null() {
                return self.dc;
            }
            *self = Self::default();
            let dc = CreateCompatibleDC(target);
            if dc.is_null() {
                return target;
            }
            let bitmap = CreateCompatibleBitmap(target, width, height);
            if bitmap.is_null() {
                DeleteDC(dc);
                return target;
            }
            let previous = SelectObject(dc, bitmap);
            if previous.is_null() || previous as isize == -1 {
                DeleteObject(bitmap);
                DeleteDC(dc);
                return target;
            }
            *self = Self {
                dc,
                bitmap,
                previous,
                width,
                height,
            };
            dc
        }
    }
}

impl Drop for Buffer {
    fn drop(&mut self) {
        unsafe {
            if !self.dc.is_null() {
                SelectObject(self.dc, self.previous);
                DeleteObject(self.bitmap);
                DeleteDC(self.dc);
            }
        }
    }
}

impl Dashboard {
    unsafe fn invalidate(&mut self) {
        self.motion.dirty = true;
        unsafe {
            InvalidateRect(self.hwnd, null(), 0);
            if !self.strip.is_null() {
                InvalidateRect(self.strip, null(), 0);
            }
        }
    }

    unsafe fn theme(&self) {
        unsafe {
            let dark: i32 = self.ui.dark.into();
            DwmSetWindowAttribute(
                self.hwnd,
                DWMWA_USE_IMMERSIVE_DARK_MODE as u32,
                (&dark as *const i32).cast(),
                std::mem::size_of::<i32>() as u32,
            );
        }
    }

    unsafe fn act(&mut self, action: Action) {
        let old_dark = self.ui.dark;
        let old_selection = self.ui.session.clone();
        let effect = self.motion.for_action(self.ui.tab, &action);
        self.motion.feedback.pressed = false;
        if !matches!(
            action,
            Action::SelectRow(_) | Action::SelectRound(..) | Action::Tab(_)
        ) {
            self.motion.feedback.hot = None;
        }
        self.ui.apply(action, &self.data);
        // 连续输入可能早于下一次 WM_PAINT。旧页控件失效，导航仍可马上切换。
        self.hits.retain(|hit| matches!(hit.action, Action::Tab(_)));
        if self.local && self.ui.session != old_selection {
            put(&self.workers.selection, self.ui.session.clone());
        }
        if self.ui.dark != old_dark {
            unsafe { self.theme() };
        }
        unsafe {
            self.motion.start(self.hwnd, effect);
            self.invalidate();
        }
    }

    unsafe fn paint(&mut self, hwnd: HWND) {
        unsafe {
            let mut ps = PAINTSTRUCT::default();
            let dc = BeginPaint(hwnd, &mut ps);
            if dc.is_null() {
                EndPaint(hwnd, &ps);
                return;
            }
            let mut bounds = RECT::default();
            GetClientRect(hwnd, &mut bounds);
            let (width, height) = (bounds.right, bounds.bottom);
            if width > 0 && height > 0 {
                let dpi = GetDpiForWindow(hwnd).max(96);
                let is_strip = hwnd == self.strip;
                let render = if is_strip {
                    let render = self.strip_buffer.prepare(dc, width, height);
                    paint::draw_strip(
                        render,
                        bounds,
                        dpi,
                        (!self.details.paused).then_some(&self.data),
                        self.ui.dark,
                        self.demo,
                        self.motion.strip_heat(),
                        self.press.is_some(),
                    );
                    render
                } else {
                    self.render_panel(dc, bounds, dpi, ps.rcPaint)
                };
                if render != dc {
                    let r = ps.rcPaint;
                    BitBlt(
                        dc,
                        r.left,
                        r.top,
                        r.right - r.left,
                        r.bottom - r.top,
                        render,
                        r.left,
                        r.top,
                        SRCCOPY,
                    );
                }
            }
            EndPaint(hwnd, &ps);
        }
    }

    // 显示窗口到首次 WM_PAINT 之间，DWM 可能先提交空白或上一次的表面。
    // 首帧在隐藏的合成表面内同步完成，后续帧照常走消息循环。
    unsafe fn show_filled(&mut self, hwnd: HWND, show: impl FnOnce()) {
        unsafe {
            if IsWindowVisible(hwnd) != 0 {
                show();
                return;
            }
            let cloak = |value: i32| {
                DwmSetWindowAttribute(
                    hwnd,
                    DWMWA_CLOAK as u32,
                    (&value as *const i32).cast(),
                    std::mem::size_of::<i32>() as u32,
                )
            };
            let cloaked = cloak(1) >= 0;
            show();
            InvalidateRect(hwnd, null(), 0);
            // 这里仍在借用 WINDOW，不能依赖 UpdateWindow 同步重入来绘制。
            self.paint(hwnd);
            GdiFlush();
            if cloaked {
                cloak(0);
            }
        }
    }

    unsafe fn show_popup(&mut self, hwnd: HWND, rect: RECT) {
        unsafe {
            self.show_filled(hwnd, || move_popup(hwnd, rect));
        }
    }

    unsafe fn replace_data(&mut self, data: Snapshot) {
        self.motion.data_changed();
        let switched = self.details.update(
            self.attach && self.local,
            &mut self.ui,
            &mut self.data,
            data,
        );
        if switched {
            put(&self.workers.selection, None);
        }
        if switched || self.details.paused {
            self.hits.clear();
            self.wheel = 0;
            unsafe {
                self.cancel_press();
                self.hide_details();
            }
        }
    }

    unsafe fn route_to(&mut self, pid: u32) {
        if !self.local || !self.workers.subscribe(pid, self.attach) {
            return;
        }
        if !self.attach && self.ui.session.take().is_some() {
            put(&self.workers.selection, None);
        }
        unsafe {
            self.replace_data(Snapshot {
                notice: WAITING.into(),
                ..Default::default()
            });
            self.invalidate();
        }
    }

    unsafe fn tick(&mut self) {
        unsafe {
            if self.attach {
                self.follow_host();
            } else {
                self.read_snapshot();
            }
        }
    }

    unsafe fn read_snapshot(&mut self) {
        unsafe {
            let Some((origin, result)) = take(&self.workers.snapshots) else {
                return;
            };
            if self.follow_only && !self.attach {
                return;
            }
            if origin.is_some_and(|route| route != self.workers.route.load(Ordering::Relaxed)) {
                return;
            }
            match result {
                Ok(snapshot) => self.replace_data(snapshot),
                Err(error) if self.details.paused || self.data.notice != error => self
                    .replace_data(Snapshot {
                        notice: error,
                        ..Default::default()
                    }),
                Err(_) => return,
            }
            self.invalidate();
        }
    }

    unsafe fn follow_host(&mut self) {
        unsafe {
            if let Some(Some(placement)) = take(&self.workers.placements) {
                if self
                    .last_host
                    .is_some_and(|old| old.hwnd != placement.hwnd || old.pid != placement.pid)
                {
                    self.route_to(0);
                }
                self.last_host = Some(placement);
            }
            if let Some(placement) = self.last_host.as_ref() {
                if let Some(rect) = placement.current_rect() {
                    if old_strip_visible(placement.hwnd as HWND) {
                        self.detach("现用状态条已在此窗口显示");
                        return;
                    }
                    let pid = placement.pid;
                    let dpi = placement.dpi;
                    self.route_to(pid);
                    self.read_snapshot();
                    if self.hold_strip() {
                        return;
                    }
                    self.show_popup(self.strip, rect);
                    if self.details.visible() {
                        self.place_details(rect, dpi);
                    }
                    return;
                }
            }
            self.cancel_press();
            if IsWindowVisible(self.strip) != 0 {
                self.motion.hover_strip(self.hwnd, self.strip, false);
                ShowWindow(self.strip, SW_HIDE);
            }
            if self.details.visible() {
                if let Some((rect, dpi)) = self.last_host.as_ref().and_then(|placement| {
                    placement
                        .detail_rect_on_resize()
                        .map(|rect| (rect, placement.dpi))
                }) {
                    self.read_snapshot();
                    if self.details.visible() {
                        self.place_details(rect, dpi);
                    }
                    return;
                }
            }
            if self.last_host.as_ref().is_some_and(|placement| {
                let host = placement.hwnd as HWND;
                GetForegroundWindow() != host || IsIconic(host) != 0
            }) {
                self.last_host = None;
            }
            self.route_to(0);
            self.hide_details();
        }
    }

    unsafe fn hide_details(&mut self) {
        unsafe {
            self.motion.reset_panel();
            if IsWindowVisible(self.hwnd) != 0 {
                ShowWindow(self.hwnd, SW_HIDE);
            }
        }
    }

    unsafe fn place_details(&mut self, strip_rect: RECT, dpi: u32) {
        unsafe {
            let mut dimensions = RECT::default();
            if GetWindowRect(self.hwnd, &mut dimensions) == 0 {
                return;
            }
            let monitor = MonitorFromRect(&strip_rect, MONITOR_DEFAULTTONEAREST);
            let mut info = MONITORINFO {
                cbSize: std::mem::size_of::<MONITORINFO>() as u32,
                ..Default::default()
            };
            if GetMonitorInfoW(monitor, &mut info) == 0 {
                return;
            }
            let work = info.rcWork;
            let multiplier = f64::from(dpi) / f64::from(self.detail_dpi);
            let width = (((dimensions.right - dimensions.left) as f64 * multiplier).round() as i32)
                .min(work.right - work.left);
            let above = (strip_rect.top - work.top).max(0);
            let below = (work.bottom - strip_rect.bottom).max(0);
            let height = (((dimensions.bottom - dimensions.top) as f64 * multiplier).round()
                as i32)
                .min(above.max(below));
            if width <= 0 || height < scale(260, dpi) {
                self.hide_details();
                return;
            }
            let left = (strip_rect.right - width)
                .max(work.left)
                .min(work.right - width);
            let top = if above >= height {
                strip_rect.top - height
            } else {
                strip_rect.bottom
            };
            self.show_popup(
                self.hwnd,
                RECT {
                    left,
                    top,
                    right: left + width,
                    bottom: top + height,
                },
            );
            self.detail_dpi = dpi;
        }
    }

    unsafe fn toggle_details(&mut self) {
        unsafe {
            if self.details.paused {
                return;
            }
            self.details.open = !self.details.open;
            if self.details.open {
                if let Some((rect, dpi)) = self.last_host.as_ref().and_then(|placement| {
                    placement.current_rect().map(|rect| (rect, placement.dpi))
                }) {
                    self.motion.start(self.hwnd, Some(Effect::Open));
                    self.place_details(rect, dpi);
                }
            } else {
                self.hide_details();
            }
        }
    }

    unsafe fn detach(&mut self, reason: &str) {
        unsafe {
            self.cancel_press();
            self.motion.reset_panel();
            self.attach = false;
            self.tray = None;
            self.workers.following.store(false, Ordering::Release);
            self.route_to(0);
            if self.follow_only {
                self.replace_data(Snapshot {
                    notice: format!("{reason}。请运行 CodexPulseRust.exe --local 打开本机记录。"),
                    ..Default::default()
                });
            }
            ShowWindow(self.strip, SW_HIDE);
            SetWindowLongPtrW(self.hwnd, GWL_EXSTYLE, WS_EX_APPWINDOW as isize);
            SetWindowPos(
                self.hwnd,
                HWND_NOTOPMOST,
                0,
                0,
                0,
                0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED,
            );
            let title = if self.demo {
                format!("{TITLE} — 模拟数据 · {reason}")
            } else {
                format!("{TITLE} — {reason}")
            };
            SetWindowTextW(self.hwnd, wide(&title).as_ptr());
            self.invalidate();
            let hwnd = self.hwnd;
            self.show_filled(hwnd, || {
                ShowWindow(hwnd, SW_SHOWNOACTIVATE);
            });
        }
    }

    unsafe fn open_standalone_from_tray(&mut self) {
        unsafe {
            if self.follow_only {
                self.workers.standalone.store(true, Ordering::Release);
                self.follow_only = false;
                self.detach("已打开本机记录");
            } else {
                self.detach("已从托盘打开独立窗口");
            }
        }
    }

    unsafe fn tray_menu(&mut self) {
        unsafe {
            self.cancel_press();
            let menu = CreatePopupMenu();
            if menu.is_null() {
                return;
            }
            let open_label = if self.follow_only {
                "打开本机记录"
            } else {
                "打开独立窗口"
            };
            AppendMenuW(menu, MF_STRING, 1, wide(open_label).as_ptr());
            AppendMenuW(menu, MF_STRING, 2, wide("退出 Codex Pulse Rust").as_ptr());
            let mut p = POINT::default();
            GetCursorPos(&mut p);
            ShowWindow(self.strip, SW_HIDE);
            self.hide_details();
            SetForegroundWindow(self.hwnd);
            let command = TrackPopupMenu(
                menu,
                TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY,
                p.x,
                p.y,
                0,
                self.hwnd,
                null(),
            );
            DestroyMenu(menu);
            PostMessageW(self.hwnd, WM_NULL, 0, 0);
            match command {
                1 => self.open_standalone_from_tray(),
                2 => PostQuitMessage(0),
                _ => {}
            }
        }
    }

    unsafe fn scroll(&mut self, delta: i32) {
        self.wheel += delta;
        let notches = self.wheel / 120;
        self.wheel %= 120;
        if notches != 0 {
            unsafe { self.act(Action::Scroll(-3 * notches)) };
        }
    }

    unsafe fn key(&mut self, key: u32) -> bool {
        let action = match key as u16 {
            VK_PRIOR if self.ui.tab == Tab::Calls => Action::Page(-1),
            VK_NEXT if self.ui.tab == Tab::Calls => Action::Page(1),
            VK_HOME if self.ui.tab == Tab::Calls => Action::Latest,
            VK_UP => Action::Scroll(-1),
            VK_DOWN => Action::Scroll(1),
            VK_ESCAPE if self.ui.open_facet.is_some() => Action::CloseMenu,
            VK_ESCAPE if self.ui.selected.is_some() || self.ui.selected_round.is_some() => {
                Action::CloseDetail
            }
            VK_ESCAPE if self.attach => {
                unsafe { self.toggle_details() };
                return true;
            }
            _ => return false,
        };
        unsafe { self.act(action) };
        true
    }

    fn hit_at(&self, x: i32, y: i32) -> Option<&Action> {
        let (x, y) = self.motion.hit_point(x, y)?;
        self.hits
            .iter()
            .rev()
            .find(|hit| hit.contains(x, y))
            .map(|hit| &hit.action)
    }
}

fn same_rect(a: RECT, b: RECT) -> bool {
    a.left == b.left && a.top == b.top && a.right == b.right && a.bottom == b.bottom
}

// 切回宿主后，详情可能已显示且位置正确，却仍在宿主后面。
fn popup_needs_update(visible: bool, style: WINDOW_EX_STYLE, old: RECT, target: RECT) -> bool {
    !visible || style & WS_EX_TOPMOST == 0 || !same_rect(old, target)
}

#[test]
fn resuming_a_host_and_detaching_while_paused_invalidate_old_snapshots() {
    let workers = Workers::new(Source::Demo, false);
    let route = || workers.route.load(Ordering::Relaxed);
    assert!(workers.subscribe(12, true));
    let first = route();
    assert!(!workers.subscribe(12, true));
    assert_eq!(first, route());
    assert!(workers.subscribe(0, true));
    assert!(workers.subscribe(12, true));
    assert_ne!(first, route());
    assert!(workers.subscribe(23, true));
    assert_eq!(route() as u32, 23);
    assert!(workers.subscribe(0, true));
    let paused = route();
    assert!(workers.subscribe(0, false));
    assert_ne!(paused, route());
}

#[test]
fn attached_popup_retries_lost_topmost_without_reordering_stable_windows() {
    let r = RECT {
        left: 0,
        top: 82,
        right: 868,
        bottom: 947,
    };
    let style = ATTACH_STYLE | WS_EX_WINDOWEDGE;
    assert_ne!(style & WS_EX_NOACTIVATE, 0);
    assert!(popup_needs_update(true, style & !WS_EX_TOPMOST, r, r));
    assert!(popup_needs_update(false, style, r, r));
    assert!(popup_needs_update(true, style, RECT::default(), r));
    assert!(!popup_needs_update(true, style, r, r));
}

unsafe fn move_popup(hwnd: HWND, r: RECT) {
    unsafe {
        let mut old = RECT::default();
        GetWindowRect(hwnd, &mut old);
        if popup_needs_update(
            IsWindowVisible(hwnd) != 0,
            GetWindowLongW(hwnd, GWL_EXSTYLE) as u32,
            old,
            r,
        ) {
            SetWindowPos(
                hwnd,
                HWND_TOPMOST,
                r.left,
                r.top,
                r.right - r.left,
                r.bottom - r.top,
                SWP_NOACTIVATE | SWP_SHOWWINDOW,
            );
        }
    }
}

unsafe fn old_strip_visible(host: HWND) -> bool {
    unsafe {
        let name = wide("Codex Pulse · 状态");
        let child = FindWindowExW(host, null_mut(), null(), name.as_ptr());
        if !child.is_null() && IsWindowVisible(child) != 0 {
            return true;
        }
        let overlay = FindWindowW(null(), name.as_ptr());
        !overlay.is_null() && GetWindow(overlay, GW_OWNER) == host && IsWindowVisible(overlay) != 0
    }
}

fn coord(lparam: LPARAM) -> (i32, i32) {
    (lparam as i16 as i32, (lparam >> 16) as i16 as i32)
}

unsafe extern "system" fn window_proc(
    hwnd: HWND,
    message: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    unsafe {
        // Win32 的窗口移动可同步重入本窗口过程。以短生命周期的借用保护状态。
        let result = WINDOW.with(|slot| {
            let Ok(mut slot) = slot.try_borrow_mut() else {
                if message == WM_CLOSE {
                    // DefWindowProcW 的默认关闭会销毁窗口，重入时延后到正常消息循环。
                    PostMessageW(hwnd, WM_CLOSE, wparam, lparam);
                    return Some(0);
                }
                return None;
            };
            let state = slot.as_mut()?;
            let strip = hwnd == state.strip;
            if strip
                && (matches!(
                    message,
                    WM_CANCELMODE
                        | WM_CAPTURECHANGED
                        | WM_KILLFOCUS
                        | WM_DPICHANGED
                        | WM_SIZE
                        | WM_DESTROY
                        | WM_MOUSELEAVE
                ) || message == WM_SHOWWINDOW && wparam == 0)
            {
                state.cancel_press();
                state.motion.hover_strip(state.hwnd, state.strip, false);
            }
            if !strip && matches!(message, WM_CANCELMODE | WM_KILLFOCUS | WM_MOUSELEAVE) {
                state.pointer(None, false);
            }
            Some(match message {
                id if state.attach && id != 0 && id == state.taskbar_created => {
                    state.tray = None;
                    state.tray = TrayIcon::add(state.hwnd, LoadIconW(null_mut(), IDI_APPLICATION));
                    if state.tray.is_none() {
                        state.detach("托盘启动失败，已切换为独立窗口");
                    }
                    0
                }
                TRAY_MESSAGE if state.attach => {
                    match (lparam & 0xffff) as u32 {
                        WM_CONTEXTMENU | WM_RBUTTONUP => state.tray_menu(),
                        NIN_SELECT | TRAY_KEYSELECT | WM_LBUTTONUP if state.follow_only => {
                            state.tray_menu()
                        }
                        NIN_SELECT | TRAY_KEYSELECT | WM_LBUTTONUP => {
                            state.open_standalone_from_tray()
                        }
                        _ => {}
                    }
                    0
                }
                WM_ERASEBKGND => 1,
                WM_PAINT => {
                    state.paint(hwnd);
                    0
                }
                WM_SETTINGCHANGE if !strip => {
                    state.motion = Motion::new();
                    state.invalidate();
                    return None;
                }
                WM_SIZE => {
                    if !strip {
                        state.motion.reset_panel();
                        state.hits.clear();
                    }
                    InvalidateRect(hwnd, null(), 0);
                    0
                }
                WM_DPICHANGED => {
                    state.motion.reset_panel();
                    if !state.attach {
                        let r = *(lparam as *const RECT);
                        SetWindowPos(
                            hwnd,
                            null_mut(),
                            r.left,
                            r.top,
                            r.right - r.left,
                            r.bottom - r.top,
                            SWP_NOACTIVATE | SWP_NOZORDER,
                        );
                    }
                    state.invalidate();
                    0
                }
                WM_GETMINMAXINFO if !strip => {
                    let size = &mut *(lparam as *mut MINMAXINFO);
                    let dpi = GetDpiForWindow(hwnd).max(96);
                    let mut r = RECT {
                        left: 0,
                        top: 0,
                        right: scale(660, dpi),
                        bottom: scale(475, dpi),
                    };
                    AdjustWindowRectExForDpi(&mut r, MAIN_STYLE, 0, 0, dpi);
                    size.ptMinTrackSize.x = r.right - r.left;
                    size.ptMinTrackSize.y = r.bottom - r.top;
                    0
                }
                WM_MOUSEACTIVATE if state.attach => MA_NOACTIVATE as LRESULT,
                WM_SETCURSOR if (lparam & 0xffff) as u32 == HTCLIENT => {
                    let mut p = POINT::default();
                    GetCursorPos(&mut p);
                    ScreenToClient(hwnd, &mut p);
                    let clickable = strip || state.hit_at(p.x, p.y).is_some();
                    SetCursor(LoadCursorW(
                        null_mut(),
                        if clickable { IDC_HAND } else { IDC_ARROW },
                    ));
                    1
                }
                WM_LBUTTONDOWN if strip => {
                    state.strip_down = true;
                    state.begin_press(lparam);
                    InvalidateRect(hwnd, null(), 0);
                    0
                }
                WM_MOUSEMOVE if strip => {
                    if state.press.is_some() {
                        state.track_press(lparam);
                    }
                    state.motion.hover_strip(state.hwnd, hwnd, true);
                    0
                }
                WM_MOUSEMOVE => {
                    let pressed = state.motion.feedback.pressed && wparam & 1 != 0;
                    state.pointer(Some(coord(lparam)), pressed);
                    0
                }
                WM_LBUTTONUP if strip => {
                    state.strip_down = false;
                    state.end_press(lparam);
                    InvalidateRect(hwnd, null(), 0);
                    0
                }
                WM_RBUTTONUP if strip => {
                    if state.follow_only {
                        state.tray_menu();
                    } else {
                        state.detach("已切换为独立窗口");
                    }
                    0
                }
                WM_LBUTTONDOWN if !strip => {
                    state.strip_down = false;
                    state.cancel_press();
                    state.pointer(Some(coord(lparam)), true);
                    0
                }
                // 非激活条拖出时，松开可能发给详情窗；不能误触详情按钮。
                WM_LBUTTONUP if !strip && state.strip_down => {
                    state.strip_down = false;
                    state.cancel_press();
                    0
                }
                WM_LBUTTONUP if !strip => {
                    let (x, y) = coord(lparam);
                    let target = state.hit_at(x, y).cloned();
                    if let Some(action) = target {
                        if state.motion.feedback.pressed
                            && Some(&action) == state.motion.feedback.hot.as_ref()
                        {
                            state.act(action);
                        }
                    } else if state.ui.open_facet.is_some() {
                        state.act(Action::CloseMenu);
                    }
                    if state.motion.feedback.pressed {
                        state.pointer(Some((x, y)), false);
                    }
                    0
                }
                WM_MOUSEWHEEL if !strip => {
                    state.scroll((wparam >> 16) as i16 as i32);
                    0
                }
                WM_KEYDOWN if !strip && state.key(wparam as u32) => 0,
                WM_TIMER if !strip && wparam == TIMER => {
                    state.tick();
                    0
                }
                WM_TIMER if !strip && wparam == FRAME_TIMER => {
                    state.motion.pump(state.hwnd, state.strip);
                    0
                }
                WM_CLOSE if state.attach => {
                    state.details.open = false;
                    state.cancel_press();
                    state.hide_details();
                    0
                }
                WM_CLOSE if !strip => {
                    PostQuitMessage(0);
                    0
                }
                WM_DESTROY if !strip => {
                    PostQuitMessage(0);
                    0
                }
                _ => return None,
            })
        });
        result.unwrap_or_else(|| DefWindowProcW(hwnd, message, wparam, lparam))
    }
}

pub fn run(opts: Options) -> Result<(), String> {
    unsafe {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        let class_name = wide(WINDOW_CLASS);
        let instance = GetModuleHandleW(null());
        let class = WNDCLASSW {
            style: CS_HREDRAW | CS_VREDRAW,
            lpfnWndProc: Some(window_proc),
            hInstance: instance,
            hCursor: LoadCursorW(null_mut(), IDC_ARROW),
            hIcon: LoadIconW(null_mut(), IDI_APPLICATION),
            lpszClassName: class_name.as_ptr(),
            ..Default::default()
        };
        if RegisterClassW(&class) == 0 {
            return Err(app_error("RegisterClassW"));
        }
        let dpi = GetDpiForSystem().max(96);
        let mut bounds = RECT {
            left: 0,
            top: 0,
            right: scale(680, dpi),
            bottom: scale(655, dpi),
        };
        let exstyle = if opts.attach {
            ATTACH_STYLE
        } else {
            WS_EX_APPWINDOW
        };
        AdjustWindowRectExForDpi(&mut bounds, MAIN_STYLE, 0, exstyle, dpi);
        let mut work = RECT::default();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, (&mut work as *mut RECT).cast(), 0);
        let (mut width, mut height) = (bounds.right - bounds.left, bounds.bottom - bounds.top);
        if work.right > work.left && work.bottom > work.top {
            width = width.min(work.right - work.left);
            height = height.min(work.bottom - work.top);
        }
        let demo = matches!(opts.source, Source::Demo);
        let follow_only = matches!(opts.source, Source::Follow);
        let local = follow_only || matches!(opts.source, Source::Local);
        let title = if demo {
            format!("{TITLE} — 模拟数据")
        } else {
            TITLE.to_owned()
        };
        let hwnd = CreateWindowExW(
            exstyle,
            class_name.as_ptr(),
            wide(&title).as_ptr(),
            MAIN_STYLE,
            CW_USEDEFAULT,
            CW_USEDEFAULT,
            width,
            height,
            null_mut(),
            null_mut(),
            instance,
            null(),
        );
        if hwnd.is_null() {
            return Err(app_error("CreateWindowExW"));
        }
        let strip = if opts.attach {
            CreateWindowExW(
                ATTACH_STYLE,
                class_name.as_ptr(),
                wide("Codex Pulse · Rust 状态").as_ptr(),
                WS_POPUP,
                0,
                0,
                1,
                1,
                null_mut(),
                null_mut(),
                instance,
                null(),
            )
        } else {
            null_mut()
        };
        if opts.attach && strip.is_null() {
            let error = app_error("CreateWindowExW 状态条");
            DestroyWindow(hwnd);
            return Err(error);
        }
        let data = if demo {
            Snapshot::demo()
        } else {
            Snapshot {
                notice: WAITING.into(),
                ..Default::default()
            }
        };
        let mut ui = UiState {
            dark: opts.dark,
            ..Default::default()
        };
        ui.refresh(&data);
        let mut state = Dashboard {
            hwnd,
            strip,
            data,
            ui,
            hits: Vec::new(),
            workers: Workers::new(opts.source, opts.attach),
            attach: opts.attach,
            local,
            follow_only,
            tray: opts
                .attach
                .then(|| TrayIcon::add(hwnd, class.hIcon))
                .flatten(),
            taskbar_created: if opts.attach {
                RegisterWindowMessageW(wide("TaskbarCreated").as_ptr())
            } else {
                0
            },
            press: None,
            strip_down: false,
            details: details::Details::default(),
            last_host: None,
            detail_dpi: dpi,
            demo,
            wheel: 0,
            buffer: Buffer::default(),
            strip_buffer: Buffer::default(),
            motion: Motion::new(),
        };
        state.theme();
        if opts.attach && state.tray.is_none() {
            state.detach("托盘启动失败，已切换为独立窗口");
        }
        WINDOW.with(|slot| *slot.borrow_mut() = Some(state));
        if SetTimer(hwnd, TIMER, 80, None) == 0 {
            let error = app_error("SetTimer");
            WINDOW.with(|slot| {
                slot.borrow_mut().take();
            });
            if !strip.is_null() {
                DestroyWindow(strip);
            }
            DestroyWindow(hwnd);
            return Err(error);
        }
        if !opts.attach {
            WINDOW.with(|slot| {
                if let Some(state) = slot.borrow_mut().as_mut() {
                    state.motion.start(hwnd, Some(Effect::Open));
                    state.show_filled(hwnd, || {
                        ShowWindow(hwnd, SW_SHOW);
                    });
                }
            });
        }
        let mut message = MSG::default();
        let result = loop {
            let status = GetMessageW(&mut message, null_mut(), 0, 0);
            if status < 0 {
                break Err(app_error("GetMessageW"));
            }
            if status == 0 {
                break Ok(());
            }
            TranslateMessage(&message);
            DispatchMessageW(&message);
        };
        KillTimer(hwnd, TIMER);
        KillTimer(hwnd, FRAME_TIMER);
        WINDOW.with(|slot| {
            slot.borrow_mut().take();
        });
        if !strip.is_null() {
            DestroyWindow(strip);
        }
        DestroyWindow(hwnd);
        result
    }
}
