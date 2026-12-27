use super::*;

#[derive(Clone, Copy, PartialEq, Eq)]
struct Host {
    hwnd: isize,
    pid: u32,
    dpi: u32,
    width: i32,
    height: i32,
}

pub(super) struct Press {
    host: Host,
    bounds: RECT,
    start: POINT,
    drag: (i32, i32),
    captured: bool,
    released: bool,
}

impl Press {
    fn matches_host(&self, host: Option<Host>) -> bool {
        Some(self.host) == host
    }

    fn inside(&self, p: POINT) -> bool {
        (self.bounds.left..self.bounds.right).contains(&p.x)
            && (self.bounds.top..self.bounds.bottom).contains(&p.y)
            && self.start.x.abs_diff(p.x) < self.drag.0 as u32
            && self.start.y.abs_diff(p.y) < self.drag.1 as u32
    }

    fn track(slot: &mut Option<Self>, point: Option<POINT>) -> Option<Self> {
        if slot
            .as_ref()
            .is_some_and(|press| !point.is_some_and(|p| press.inside(p)))
        {
            return slot.take();
        }
        None
    }

    fn holds(&mut self, host: Option<Host>, down: bool, queued_up: bool) -> bool {
        // 物理键可能早于队列中的 UP 松开。连续两个周期都没有消息才回收。
        let lost = !down && self.released && !queued_up;
        self.released = !down;
        self.matches_host(host) && !lost
    }
}

unsafe fn screen_point(hwnd: HWND, param: LPARAM) -> Option<POINT> {
    let (x, y) = coord(param);
    let mut point = POINT { x, y };
    (ClientToScreen(hwnd, &mut point) != 0).then_some(point)
}

impl Dashboard {
    unsafe fn press_host(&self) -> Option<Host> {
        let h = self.last_host.as_ref()?;
        if !self.attach || IsWindowVisible(self.strip) == 0 {
            return None;
        }
        h.current_rect()?;
        let mut r = RECT::default();
        (GetClientRect(h.hwnd as HWND, &mut r) != 0).then_some(Host {
            hwnd: h.hwnd,
            pid: h.pid,
            dpi: h.dpi,
            width: r.right - r.left,
            height: r.bottom - r.top,
        })
    }

    pub(super) unsafe fn begin_press(&mut self, param: LPARAM) {
        self.cancel_press();
        let Some(host) = self.press_host() else {
            return;
        };
        let Some(start) = screen_point(self.strip, param) else {
            return;
        };
        let mut bounds = RECT::default();
        if GetWindowRect(self.strip, &mut bounds) == 0 {
            return;
        }
        let mut press = Press {
            host,
            bounds,
            start,
            drag: (
                GetSystemMetricsForDpi(SM_CXDRAG, host.dpi).max(1),
                GetSystemMetricsForDpi(SM_CYDRAG, host.dpi).max(1),
            ),
            captured: false,
            released: false,
        };
        if !press.inside(start) {
            return;
        }
        SetCapture(self.strip);
        press.captured = GetCapture() == self.strip;
        let mut track = TRACKMOUSEEVENT {
            cbSize: std::mem::size_of::<TRACKMOUSEEVENT>() as u32,
            dwFlags: TME_LEAVE,
            hwndTrack: self.strip,
            ..Default::default()
        };
        TrackMouseEvent(&mut track);
        self.press = Some(press);
    }

    unsafe fn release_press(&self, press: Press) -> Option<Press> {
        // ReleaseCapture 同步发送 WM_CAPTURECHANGED，先取出，避免重复处理。

        if press.captured {
            if GetCapture() != self.strip {
                return None;
            }
            ReleaseCapture();
        }
        Some(press)
    }

    pub(super) unsafe fn cancel_press(&mut self) {
        if let Some(press) = self.press.take() {
            self.release_press(press);
        }
    }

    pub(super) unsafe fn track_press(&mut self, param: LPARAM) {
        if let Some(press) = Press::track(&mut self.press, screen_point(self.strip, param)) {
            self.release_press(press);
        }
    }

    pub(super) unsafe fn hold_strip(&mut self) -> bool {
        if self.press.is_none() {
            return false;
        }
        let host = self.press_host();
        let button = if GetSystemMetrics(SM_SWAPBUTTON) != 0 {
            VK_RBUTTON
        } else {
            VK_LBUTTON
        };
        let down = GetAsyncKeyState(button as i32) < 0;
        let queued = !down
            && PeekMessageW(
                &mut MSG::default(),
                self.strip,
                WM_LBUTTONUP,
                WM_LBUTTONUP,
                PM_NOREMOVE,
            ) != 0;
        let press = self.press.as_mut().unwrap();
        if press.holds(host, down, queued) && (!press.captured || GetCapture() == self.strip) {
            return true;
        }
        self.cancel_press();
        false
    }

    pub(super) unsafe fn end_press(&mut self, param: LPARAM) {
        self.track_press(param);
        let press = self.press.take().and_then(|p| self.release_press(p));
        if self.attach {
            let chat = self.data.active_session.clone();
            self.follow_host();
            if chat == self.data.active_session
                && press.is_some_and(|p| p.matches_host(self.press_host()))
            {
                self.toggle_details();
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const HOST: Host = Host {
        hwnd: 1,
        pid: 2,
        dpi: 120,
        width: 1280,
        height: 900,
    };
    const CENTER: POINT = POINT { x: -100, y: 115 };
    fn press() -> Press {
        Press {
            host: HOST,
            bounds: RECT {
                left: -200,
                right: 0,
                top: 100,
                bottom: 131,
            },
            start: CENTER,
            drag: (5, 5),
            captured: false,
            released: false,
        }
    }

    #[test]
    fn translation_preserves_original_target_until_one_release() {
        for dy in [-25, -16, 16, 25] {
            assert!(!(100 + dy..131 + dy).contains(&CENTER.y));
            let mut slot = Some(press());
            for _ in 0..2 {
                assert!(slot.as_mut().unwrap().holds(Some(HOST), true, false));
            }
            assert!(Press::track(&mut slot, Some(CENTER)).is_none());
            assert!(slot.take().is_some_and(|p| p.matches_host(Some(HOST))));
            assert!(slot.take().is_none());
        }
    }

    #[test]
    fn drag_or_leave_then_return_cannot_rearm() {
        for point in [
            Some(POINT { x: -95, y: 115 }),
            Some(POINT { x: -100, y: 131 }),
            None,
        ] {
            let mut slot = Some(press());
            assert!(Press::track(&mut slot, point).is_some());
            Press::track(&mut slot, Some(CENTER));
            assert!(slot.is_none());
        }
        let mut edge = press();
        edge.start.y = 100;
        assert!(!edge.inside(POINT { x: -100, y: 99 }));
    }

    #[test]
    fn invalid_or_resized_host_cancels() {
        for host in [
            None,
            Some(Host { hwnd: 3, ..HOST }),
            Some(Host { pid: 4, ..HOST }),
            Some(Host { dpi: 144, ..HOST }),
            Some(Host {
                width: 1279,
                ..HOST
            }),
            Some(Host {
                height: 901,
                ..HOST
            }),
        ] {
            assert!(!press().holds(host, true, false));
            assert!(!press().matches_host(host));
        }
    }

    #[test]
    fn queued_release_survives_timer_but_missing_release_expires() {
        let mut p = press();
        assert!(p.holds(Some(HOST), false, false));
        assert!(p.holds(Some(HOST), false, true));
        assert!(!p.holds(Some(HOST), false, false));
    }
}
