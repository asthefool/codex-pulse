use super::*;
use std::time::Instant;

pub(super) const FRAME_TIMER: usize = 2;

#[derive(Clone, Copy)]
pub(super) enum Effect {
    Open,
    Tab { from: f64, to: f64 },
    Detail,
    Change,
    Hover(RECT),
}

impl Effect {
    fn duration(self) -> u64 {
        match self {
            Self::Tab { .. } => 165,
            Self::Open | Self::Detail => 145,
            Self::Change => 115,
            Self::Hover(_) => 95,
        }
    }
}

fn eased(elapsed: Duration, millis: u64) -> f64 {
    let t = (elapsed.as_secs_f64() * 1000.0 / millis as f64).min(1.0);
    1.0 - (1.0 - t).powi(3)
}

fn tab_index(tab: Tab) -> f64 {
    match tab {
        Tab::Overview => 0.0,
        Tab::Calls => 1.0,
        Tab::Usage => 2.0,
        Tab::Sessions => 3.0,
        Tab::Settings => 4.0,
    }
}

struct Transition {
    effect: Effect,
    started: Option<Instant>,
}

impl Transition {
    fn progress(&self) -> f64 {
        self.started
            .map_or(0.0, |at| eased(at.elapsed(), self.effect.duration()))
    }

    fn tab_position(&self) -> Option<f64> {
        if let Effect::Tab { from, to } = self.effect {
            Some(from + (to - from) * self.progress())
        } else {
            None
        }
    }
}

#[derive(Default)]
pub(super) struct Motion {
    pub feedback: paint::Feedback,
    pub dirty: bool,
    enabled: bool,
    ticking: bool,
    transition: Option<Transition>,
    // 上一帧已送屏的位移，命中检测使用这组坐标，不拿当前时间外推。
    shift: (i32, i32, i32),
    before: Buffer,
    after: Buffer,
    strip_hot: bool,
    strip_start: Option<(Instant, f64)>,
}

impl Motion {
    pub fn hit_point(&self, x: i32, y: i32) -> Option<(i32, i32)> {
        let (top, dx, dy) = self.shift;
        if y < top {
            Some((x, y))
        } else {
            (y >= top + dy).then_some((x - dx, y - dy))
        }
    }

    pub fn data_changed(&mut self) {
        // 悬停计时器只刷新命中区域，不能让整页新数据只混入一半。
        if matches!(
            self.transition.as_ref().map(|t| t.effect),
            Some(Effect::Hover(_))
        ) {
            self.transition = None;
        }
        self.dirty = true;
    }

    pub unsafe fn new() -> Self {
        let mut enabled: i32 = 0;
        SystemParametersInfoW(
            SPI_GETCLIENTAREAANIMATION,
            0,
            (&mut enabled as *mut i32).cast(),
            0,
        );
        Self {
            enabled: enabled != 0,
            dirty: true,
            ..Self::default()
        }
    }

    pub fn reset_panel(&mut self) {
        self.shift = (0, 0, 0);
        self.feedback = paint::Feedback::default();
        self.transition = None;
        self.dirty = true;
    }

    pub fn for_action(&self, tab: Tab, action: &Action) -> Option<Effect> {
        match action {
            Action::Scroll(_) => None,
            Action::Tab(next) if tab != *next => Some(Effect::Tab {
                from: self
                    .transition
                    .as_ref()
                    .and_then(Transition::tab_position)
                    .unwrap_or_else(|| tab_index(tab)),
                to: tab_index(*next),
            }),
            Action::SelectRow(_) => Some(Effect::Detail),
            _ => Some(Effect::Change),
        }
    }

    unsafe fn schedule(&mut self, hwnd: HWND) -> bool {
        if !self.enabled {
            return false;
        }
        if !self.ticking {
            self.ticking = SetTimer(hwnd, FRAME_TIMER, 10, None) != 0;
        }
        self.ticking
    }

    pub unsafe fn start(&mut self, hwnd: HWND, effect: Option<Effect>) {
        self.dirty = true;
        self.transition = effect
            .filter(|_| self.schedule(hwnd))
            .map(|effect| Transition {
                effect,
                started: None,
            });
    }

    pub unsafe fn pump(&mut self, hwnd: HWND, strip: HWND) {
        if let Some(anim) = &self.transition {
            if IsWindowVisible(hwnd) == 0 || IsIconic(hwnd) != 0 {
                self.reset_panel();
            } else {
                match &anim.effect {
                    Effect::Hover(r) => InvalidateRect(hwnd, r, 0),
                    _ => InvalidateRect(hwnd, null(), 0),
                };
            }
        }
        if let Some((at, _)) = self.strip_start {
            if at.elapsed() >= Duration::from_millis(110) {
                self.strip_start = None;
            }
            InvalidateRect(strip, null(), 0);
        }
        if self.transition.is_none() && self.strip_start.is_none() {
            KillTimer(hwnd, FRAME_TIMER);
            self.ticking = false;
        }
    }

    pub fn strip_heat(&self) -> f64 {
        let to = f64::from(self.strip_hot);
        self.strip_start.map_or(to, |(at, from)| {
            from + (to - from) * eased(at.elapsed(), 110)
        })
    }

    pub unsafe fn hover_strip(&mut self, hwnd: HWND, strip: HWND, hot: bool) {
        if hot == self.strip_hot {
            return;
        }
        if hot {
            track_leave(strip);
        }
        self.strip_start = self
            .schedule(hwnd)
            .then(|| (Instant::now(), self.strip_heat()));
        self.strip_hot = hot;
        InvalidateRect(strip, null(), 0);
    }
}

unsafe fn track_leave(hwnd: HWND) {
    TrackMouseEvent(&mut TRACKMOUSEEVENT {
        cbSize: std::mem::size_of::<TRACKMOUSEEVENT>() as u32,
        dwFlags: TME_LEAVE,
        hwndTrack: hwnd,
        ..Default::default()
    });
}

impl Dashboard {
    pub(super) unsafe fn pointer(&mut self, point: Option<(i32, i32)>, down: bool) {
        let hot = point.and_then(|(x, y)| self.hit_at(x, y)).cloned();
        let old = &self.motion.feedback;
        let pressed = down && hot.is_some() && (!old.pressed || old.hot == hot);
        if old.hot == hot && old.pressed == pressed {
            return;
        }
        if hot.is_some() && old.hot.is_none() {
            track_leave(self.hwnd);
        }
        // 快速掠过多行时，合并尚未完全退色的区域，避免留下旧高亮。
        let mut region = match self.motion.transition.as_ref().map(|t| t.effect) {
            Some(Effect::Hover(r)) => r,
            _ => RECT::default(),
        };
        for hit in &self.hits {
            if Some(&hit.action) == old.hot.as_ref() || Some(&hit.action) == hot.as_ref() {
                let [left, top, right, bottom] = hit.rect;
                let other = RECT {
                    left,
                    top,
                    right,
                    bottom,
                };
                let previous = region;
                UnionRect(&mut region, &previous, &other);
            }
        }
        self.motion.feedback.hot = hot;
        self.motion.feedback.heat = 1.0;
        self.motion.feedback.pressed = pressed;
        let updating = match &self.motion.transition {
            Some(t) => !matches!(t.effect, Effect::Hover(_)),
            None => self.motion.dirty,
        };
        if updating {
            self.motion.dirty = true;
            InvalidateRect(self.hwnd, null(), 0);
            return;
        }
        InflateRect(&mut region, 3, 3);
        self.motion
            .start(self.hwnd, (!pressed).then_some(Effect::Hover(region)));
        InvalidateRect(self.hwnd, &region, 0);
    }

    // 仅布局不变的悬停过渡能混合两帧。其余只在纯色底上呈现目标快照，
    // 避免新旧数字重叠。每次状态变化只绘制一次终点。
    pub(super) unsafe fn render_panel(
        &mut self,
        dc: HDC,
        bounds: RECT,
        dpi: u32,
        dirty: RECT,
    ) -> HDC {
        let (w, h) = (bounds.right, bounds.bottom);
        let m = &mut self.motion;
        let resized = self.buffer.width != w || self.buffer.height != h;
        let render = self.buffer.prepare(dc, w, h);
        if resized || render == dc {
            m.dirty = true;
            if render == dc
                || !matches!(m.transition.as_ref().map(|t| t.effect), Some(Effect::Open))
            {
                m.transition = None;
            }
        }
        if m.transition.is_some()
            && (m.before.prepare(dc, w, h) == dc || m.after.prepare(dc, w, h) == dc)
        {
            m.transition = None;
            m.dirty = true;
        }
        if m.dirty {
            let target = if m.transition.is_some() {
                m.after.dc
            } else {
                render
            };
            paint::clamp_scroll(dpi, h, &self.data, &mut self.ui);
            self.hits =
                paint::draw_interactive(target, w, h, dpi, &self.data, &self.ui, &m.feedback);
            m.dirty = false;
        }
        m.shift = (0, 0, 0);
        let Some(anim) = &mut m.transition else {
            return render;
        };
        if anim.started.is_none() {
            if matches!(anim.effect, Effect::Hover(_)) {
                BitBlt(m.before.dc, 0, 0, w, h, render, 0, 0, SRCCOPY);
            } else {
                SetDCBrushColor(m.before.dc, GetPixel(m.after.dc, 0, 0));
                FillRect(m.before.dc, &bounds, GetStockObject(DC_BRUSH));
            }
            anim.started = Some(Instant::now());
        }
        let p = anim.progress();
        let mut area = bounds;
        let mut shift = (0, 0);
        let mut opacity = 0.80 + 0.20 * p;
        let offset = |dip| (f64::from(scale(dip, dpi)) * (1.0 - p)).round() as i32;
        let mut ok = p < 1.0;
        if ok {
            match anim.effect {
                Effect::Open => {
                    shift.1 = offset(8);
                }
                Effect::Tab { from, to } => {
                    let top = scale(paint::CONTENT_TOP, dpi).min(h);
                    BitBlt(render, 0, 0, w, top, m.after.dc, 0, 0, SRCCOPY);
                    area.top = area.top.max(top);
                    shift.0 = offset(if to > from { 8 } else { -8 });
                }
                Effect::Detail => {
                    // 用实际关闭按钮的位置定位详情卡片，表格和页脚保持原位。
                    if let Some(close) = self
                        .hits
                        .iter()
                        .find(|hit| hit.action == Action::CloseDetail)
                    {
                        let split = (close.rect[1] - scale(9, dpi)).clamp(area.top, area.bottom);
                        BitBlt(render, 0, 0, w, split, m.after.dc, 0, 0, SRCCOPY);
                        area.top = split;
                        shift.1 = offset(7);
                    } else {
                        ok = false;
                    }
                }
                Effect::Hover(_) => {
                    opacity = p;
                    area = dirty;
                }
                Effect::Change => opacity = 0.92 + 0.08 * p,
            }
        }
        if !ok || !compose(render, m.before.dc, m.after.dc, area, shift, opacity) {
            BitBlt(render, 0, 0, w, h, m.after.dc, 0, 0, SRCCOPY);
            m.transition = None;
        } else {
            m.shift = (area.top, shift.0, shift.1);
            if let Some(position) = anim.tab_position() {
                paint::draw_indicator(render, w, dpi, self.ui.dark, position);
            }
        }
        render
    }
}

unsafe fn compose(
    render: HDC,
    before: HDC,
    after: HDC,
    r: RECT,
    (dx, dy): (i32, i32),
    opacity: f64,
) -> bool {
    let (w, h) = (r.right - r.left, r.bottom - r.top);
    if w <= dx.abs() || h <= dy {
        return false;
    }
    BitBlt(render, r.left, r.top, w, h, before, r.left, r.top, SRCCOPY);
    let (w, h) = (w - dx.abs(), h - dy);
    GdiAlphaBlend(
        render,
        r.left + dx.max(0),
        r.top + dy,
        w,
        h,
        after,
        r.left + (-dx).max(0),
        r.top,
        w,
        h,
        BLENDFUNCTION {
            BlendOp: AC_SRC_OVER as u8,
            SourceConstantAlpha: (opacity * 255.0).round() as u8,
            ..Default::default()
        },
    ) != 0
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn moving_content_hits_its_visible_location_and_never_the_stationary_header() {
        let mut motion = Motion {
            shift: (90, -8, 0),
            ..Default::default()
        };
        assert_eq!(motion.hit_point(30, 70), Some((30, 70)));
        assert_eq!(motion.hit_point(30, 93), Some((38, 93)));
        motion.shift = (410, 0, 7);
        assert_eq!(motion.hit_point(30, 406), Some((30, 406)));
        assert_eq!(motion.hit_point(30, 414), None);
        assert_eq!(motion.hit_point(30, 423), Some((30, 416)));
    }

    #[test]
    fn rapid_navigation_resumes_from_visible_position_and_scroll_never_queues() {
        let mut motion = Motion {
            transition: Some(Transition {
                effect: Effect::Tab {
                    from: 1.75,
                    to: 4.0,
                },
                started: None,
            }),
            ..Default::default()
        };
        let next = motion.for_action(Tab::Settings, &Action::Tab(Tab::Overview));
        assert!(matches!(
            next,
            Some(Effect::Tab {
                from: 1.75,
                to: 0.0
            })
        ));
        assert!(motion.for_action(Tab::Calls, &Action::Scroll(3)).is_none());
        // 关闭动效时，动作不等待计时器。
        unsafe { motion.start(null_mut(), next) };
        assert!(motion.transition.is_none() && !motion.ticking && motion.dirty);
        assert_eq!(eased(Duration::ZERO, 145), 0.0);
        assert_eq!(eased(Duration::from_millis(300), 145), 1.0);
    }

    #[test]
    fn data_update_cancels_partial_hover_blending() {
        let mut motion = Motion {
            transition: Some(Transition {
                effect: Effect::Hover(RECT::default()),
                started: Some(Instant::now()),
            }),
            ..Default::default()
        };
        motion.data_changed();
        assert!(motion.transition.is_none() && motion.dirty);
    }

    unsafe fn surface(w: i32, h: i32) -> Buffer {
        let dc = CreateCompatibleDC(null_mut());
        let info = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: w,
                biHeight: -h,
                biPlanes: 1,
                biBitCount: 32,
                ..Default::default()
            },
            ..Default::default()
        };
        let bitmap = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &mut null_mut(), null_mut(), 0);
        assert!(!bitmap.is_null());
        let previous = SelectObject(dc, bitmap);
        assert!(!previous.is_null());
        Buffer {
            dc,
            bitmap,
            previous,
            width: w,
            height: h,
        }
    }

    #[test]
    fn cached_frames_clip_hover_and_keep_the_indicator_inside_the_header() {
        unsafe {
            let _graphics = paint::Graphics::start();
            let (w, h, dpi) = (850, 819, 120);
            let before = surface(w, h);
            let after = surface(w, h);
            let render = surface(w, h);
            PatBlt(before.dc, 0, 0, w, h, BLACKNESS);
            PatBlt(render.dc, 0, 0, w, h, BLACKNESS);
            PatBlt(after.dc, 0, 0, w, h, WHITENESS);
            let row = RECT {
                left: 16,
                top: 150,
                right: w - 16,
                bottom: 190,
            };
            assert!(compose(render.dc, before.dc, after.dc, row, (0, 0), 0.5));
            assert_eq!(GetPixel(render.dc, 15, 155), 0);
            assert!((126..=129).contains(&(GetPixel(render.dc, 16, 155) & 255)));
            assert_eq!(GetPixel(render.dc, 16, 190), 0);
            let top = scale(paint::CONTENT_TOP, dpi);
            let area = RECT {
                left: 0,
                top,
                right: w,
                bottom: h,
            };
            let mut times = Vec::new();
            for i in 0..32 {
                let p = f64::from(i) / 32.0;
                let now = Instant::now();
                BitBlt(render.dc, 0, 0, w, top, after.dc, 0, 0, SRCCOPY);
                assert!(compose(render.dc, before.dc, after.dc, area, (3, 0), p));
                paint::draw_indicator(render.dc, w, dpi, false, 4.0 * p);
                GdiFlush();
                times.push(now.elapsed());
            }
            times.sort();
            eprintln!(
                "850x819, 120 DPI, cached blend + indicator: median {:?}, p95 {:?}",
                times[16], times[30]
            );
            assert_eq!(GetPixel(render.dc, w / 2, top - 1), 0xffffff);
            assert_eq!(GetPixel(render.dc, 1, top), 0);
            assert_ne!(GetPixel(render.dc, 8, top), 0);
        }
    }
}
