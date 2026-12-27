//! DPI-scaled Win32 dashboard. The same rectangles drive drawing and hit testing.
#[path = "paint/calls.rs"]
mod calls;
#[path = "paint/gdi.rs"]
mod gdi;
#[path = "paint/pages.rs"]
mod pages;

use crate::model::{Action, Hit, Row, Session, Snapshot, Tab, UiState};
pub use gdi::Graphics;
use gdi::{blend, dip, Canvas, CENTER, LEFT, RIGHT};
use windows_sys::Win32::Graphics::Gdi::HDC;

pub(crate) const CONTENT_TOP: i32 = 90;
const CONTENT_MARGIN: i32 = 16;
const CONTENT_BOTTOM: i32 = 14;
const CHART_COLORS: [u32; 6] = [0x0eaa91, 0x6377e5, 0xe09241, 0x9b73d7, 0xd15978, 0x5798bb];

#[derive(Clone, Copy)]
struct Palette {
    frame: u32,
    panel: u32,
    text: u32,
    secondary: u32,
    subtle: u32,
    line: u32,
    rail: u32,
    alternate: u32,
    choice: u32,
    choice_line: u32,
    select: u32,
    accent: u32,
    green: u32,
    blue: u32,
    purple: u32,
    amber: u32,
    red: u32,
    primary_badge: u32,
    child_badge: u32,
    child_ink: u32,
}

impl Palette {
    fn new(dark: bool) -> Self {
        if dark {
            Self {
                frame: 0x0c141c,
                panel: 0x131f2a,
                text: 0xeef6fa,
                secondary: 0xb4c5d3,
                subtle: 0x8fa5b6,
                line: 0x253542,
                rail: 0x1c2b38,
                alternate: 0x172632,
                choice: 0x304556,
                choice_line: 0x354a5a,
                select: 0x163c3b,
                accent: 0x53e2bb,
                green: 0x54dbaa,
                blue: 0x99b5ff,
                purple: 0xc0a4ff,
                amber: 0xffb67a,
                red: 0xff8885,
                primary_badge: 0x194139,
                child_badge: 0x402e26,
                child_ink: 0xffba83,
            }
        } else {
            Self {
                frame: 0xf1f5f7,
                panel: 0xffffff,
                text: 0x142738,
                secondary: 0x455d70,
                subtle: 0x637786,
                line: 0xdce6eb,
                rail: 0xeaf0f3,
                alternate: 0xf6f9fa,
                choice: 0xffffff,
                choice_line: 0xd2dfe6,
                select: 0xddf5ee,
                accent: 0x00796b,
                green: 0x007760,
                blue: 0x445dbe,
                purple: 0x7650b3,
                amber: 0xa85110,
                red: 0xc33c47,
                primary_badge: 0xdef5ed,
                child_badge: 0xfff0e3,
                child_ink: 0xa44d10,
            }
        }
    }
}

#[derive(Default, Clone)]
pub struct Feedback {
    pub hot: Option<Action>,
    pub heat: f64,
    pub pressed: bool,
}

struct Panel<'a> {
    feedback: &'a Feedback,
    c: Canvas,
    p: Palette,
    width: i32,
    height: i32,
    data: &'a Snapshot,
    ui: &'a UiState,
    hits: Vec<Hit>,
}

#[cfg(test)]
pub fn draw(dc: HDC, width: i32, height: i32, dpi: u32, data: &Snapshot, ui: &UiState) -> Vec<Hit> {
    draw_interactive(dc, width, height, dpi, data, ui, &Feedback::default())
}

pub fn draw_indicator(dc: HDC, width: i32, dpi: u32, dark: bool, position: f64) {
    let c = Canvas::new(dc, dpi);
    let p = Palette::new(dark);
    let w = dip(width, dpi);
    c.fill([0, 76, w + 1, 81], p.frame);
    indicator(&c, p, w, position);
}

fn indicator(c: &Canvas, p: Palette, width: i32, position: f64) {
    let span = width - 2 * CONTENT_MARGIN;
    let mid = CONTENT_MARGIN + ((position + 0.5) * f64::from(span) / 5.).round() as i32;
    let half =
        (span / 16).clamp(24, 48) + (position.fract() * (1. - position.fract()) * 42.) as i32;
    c.fill([CONTENT_MARGIN, 79, width - CONTENT_MARGIN, 80], p.line);
    c.round([mid - half, 77, mid + half, 80], 2, p.accent, p.accent);
}

pub fn draw_interactive(
    dc: HDC,
    width: i32,
    height: i32,
    dpi: u32,
    data: &Snapshot,
    ui: &UiState,
    feedback: &Feedback,
) -> Vec<Hit> {
    if width <= 0 || height <= 0 {
        return Vec::new();
    }
    let mut panel = Panel::new(dc, width, height, dpi, data, ui, feedback);
    panel
        .c
        .fill([0, 0, panel.width + 1, panel.height + 1], panel.p.frame);
    panel.header();
    match ui.tab {
        Tab::Overview => panel.overview(),
        Tab::Calls => panel.calls(),
        Tab::Usage => panel.usage(),
        Tab::Sessions => panel.sessions(),
        Tab::Settings => panel.settings(),
    }
    panel.hits
}

impl<'a> Panel<'a> {
    fn new(
        dc: HDC,
        width: i32,
        height: i32,
        dpi: u32,
        data: &'a Snapshot,
        ui: &'a UiState,
        feedback: &'a Feedback,
    ) -> Self {
        Self {
            c: Canvas::new(dc, dpi),
            p: Palette::new(ui.dark),
            width: dip(width, dpi),
            height: dip(height, dpi),
            data,
            ui,
            feedback,
            hits: Vec::with_capacity(32),
        }
    }
    fn heat(&self, action: &Action) -> f64 {
        if self.feedback.hot.as_ref() == Some(action) {
            self.feedback.heat
        } else {
            0.
        }
    }
    fn interactive(&self, _bounds: [i32; 4], action: &Action, base: u32) -> u32 {
        let down = self.feedback.pressed && self.feedback.hot.as_ref() == Some(action);
        let strength = if down {
            0.20
        } else {
            self.heat(action) * if self.ui.dark { 0.105 } else { 0.08 }
        };
        blend(base, self.p.accent, strength)
    }
    fn hit(&mut self, bounds: [i32; 4], action: Action) {
        let r = self.c.rect(bounds);
        if r.right > r.left && r.bottom > r.top {
            self.hits.push(Hit {
                rect: [r.left, r.top, r.right, r.bottom],
                action,
            });
        }
    }
    fn card(&self, bounds: [i32; 4]) {
        let [l, t, r, b] = bounds;
        self.c.round(
            [l, t + 2, r, b + 2],
            14,
            blend(
                self.p.frame,
                0x000c19,
                if self.ui.dark { 0.22 } else { 0.034 },
            ),
            self.p.frame,
        );
        self.c.round(bounds, 14, self.p.panel, self.p.line);
    }
    fn button(&mut self, bounds: [i32; 4], label: &str, selected: bool, action: Action) {
        let ink = if selected {
            self.p.accent
        } else {
            blend(self.p.secondary, self.p.accent, self.heat(&action))
        };
        if selected || self.heat(&action) > 0. {
            let bg = self.interactive(
                bounds,
                &action,
                if selected { self.p.choice } else { self.p.rail },
            );
            self.c.round(
                bounds,
                7,
                bg,
                if selected { self.p.choice_line } else { bg },
            );
        }
        self.c.text(bounds, label, 13, ink, selected, CENTER);
        self.hit(bounds, action);
    }
    fn empty(&mut self, bounds: [i32; 4], label: &str, detail: &str) {
        let y = (bounds[3] + bounds[1]) / 2;
        self.c.text(
            [bounds[0] + 16, y - 26, bounds[2] - 16, y],
            label,
            17,
            self.p.text,
            true,
            CENTER,
        );
        self.c.text(
            [bounds[0] + 16, y + 1, bounds[2] - 16, y + 23],
            detail,
            13,
            self.p.secondary,
            false,
            CENTER,
        );
    }
    fn selected_session(&self) -> Option<&'a Session> {
        let id = self
            .ui
            .session
            .as_ref()
            .or(self.data.active_session.as_ref());
        id.and_then(|id| self.data.sessions.iter().find(|session| &session.id == id))
    }
    fn header(&mut self) {
        let session = self.selected_session();
        let title = session
            .map(|s| s.title.as_str())
            .filter(|s| !s.is_empty())
            .unwrap_or("Codex Pulse");
        let notice = self.data.notice.as_str();
        let badge = match notice {
            "" => None,
            "离线演示" => Some(("模拟数据", self.p.accent)),
            text if text.contains("读取本机历史") && text.contains("不可用") => {
                Some(("部分记录更新中", self.p.amber))
            }
            text if text.contains("统计仍在更新") => Some(("统计更新中", self.p.accent)),
            text if text.contains("不可用") || text.contains("无法") => {
                Some(("部分记录不可用", self.p.amber))
            }
            text if text.contains("等待") => Some(("等待记录", self.p.secondary)),
            _ => Some(("记录状态有变", self.p.amber)),
        };
        let status = session.map_or("等待会话", |s| status_label(&s.status));
        let latest = session.and_then(|s| {
            self.data
                .rows
                .iter()
                .filter(|r| r.session_id == s.id)
                .max_by_key(|r| (r.timestamp_ms, r.step))
        });
        let edge = self.width - CONTENT_MARGIN;
        let status_ink = match status {
            "进行中" => self.p.green,
            "失败" => self.p.red,
            "已中断" => self.p.amber,
            _ => self.p.subtle,
        };
        let status_left = edge - self.c.text_width(status, 12, false) - 2;
        self.c.dot(status_left - 12, 21, 6, status_ink);
        self.c.text(
            [status_left, 6, edge, 42],
            status,
            12,
            self.p.secondary,
            false,
            RIGHT,
        );
        let mut title_right = status_left - 26;
        if let Some(row) = latest {
            if !row.effort.is_empty() {
                let label = effort_name(&row.effort);
                let x = title_right - (self.c.text_width(label, 11, true) + 14).min(79);
                self.c
                    .round([x, 14, title_right, 34], 6, self.p.rail, self.p.line);
                self.c.text(
                    [x + 3, 14, title_right - 3, 34],
                    label,
                    11,
                    self.p.secondary,
                    true,
                    CENTER,
                );
                title_right = x - 7;
            }
            let model = model_name(&row.model);
            let left = title_right
                - (self.c.text_width(model, 13, true) + 4).min((self.width / 3).clamp(116, 300));
            self.c.text(
                [left, 6, title_right, 42],
                model,
                13,
                self.p.secondary,
                true,
                RIGHT,
            );
            title_right = left - 14;
        }
        let x = CONTENT_MARGIN;
        let logo = if self.ui.dark { 0x163d3d } else { 0x0b3939 };
        self.c.round(
            [x, 10, x + 28, 38],
            9,
            logo,
            blend(logo, self.p.accent, 0.25),
        );
        pulse(&self.c, x + 5, 24, 0x6ff4ce);
        let start = x + 38;
        if let Some((label, ink)) = badge {
            let w = self.c.text_width(label, 11, true) + 14;
            let end = (start + self.c.text_width(title, 16, true) + 10 + w).min(title_right);
            let bg = blend(self.p.frame, ink, if self.ui.dark { 0.13 } else { 0.085 });
            self.c.round([end - w, 14, end, 34], 6, bg, bg);
            self.c
                .text([end - w, 14, end, 34], label, 11, ink, true, CENTER);
            title_right = end - w - 7;
        }
        self.c.text(
            [start, 5, title_right, 42],
            title,
            16,
            self.p.text,
            true,
            LEFT,
        );
        let mut selected = 0;
        let span = edge - x;
        let center = |i: f64| x + ((i + 0.5) * f64::from(span) / 5.).round() as i32;

        for (i, (tab, label)) in [
            (Tab::Overview, "概览"),
            (Tab::Calls, "调用明细"),
            (Tab::Usage, "用量统计"),
            (Tab::Sessions, "代理与会话"),
            (Tab::Settings, "设置"),
        ]
        .into_iter()
        .enumerate()
        {
            let active = self.ui.tab == tab;
            if active {
                selected = i;
            }
            let action = Action::Tab(tab);
            let color = if active {
                self.p.accent
            } else {
                blend(self.p.secondary, self.p.accent, self.heat(&action))
            };
            let w = self.c.text_width(label, 13, active);
            let mid = center(i as f64);
            let bounds = [
                x + span * i as i32 / 5,
                44,
                x + span * (i as i32 + 1) / 5,
                80,
            ];
            if self.heat(&action) > 0. {
                let bg = self.interactive(bounds, &action, self.p.frame);
                self.c
                    .round([bounds[0] + 3, 45, bounds[2] - 3, 76], 8, bg, bg);
            }
            let start = mid - (w + 23) / 2;
            self.icon(tab, start, 54, color);
            self.c.text(
                [start + 22, 43, bounds[2], 78],
                label,
                13,
                color,
                active,
                LEFT,
            );
            self.hit(bounds, action);
        }
        indicator(&self.c, self.p, self.width, selected as f64);
    }
    fn icon(&self, tab: Tab, x: i32, y: i32, color: u32) {
        let stroke = |points: &[(i32, i32)]| {
            let positions: Vec<_> = points.iter().map(|&(dx, dy)| (x + dx, y + dy)).collect();
            self.c.line(&positions, color, 1);
        };
        match tab {
            Tab::Overview => stroke(&[(0, 6), (3, 6), (5, 1), (8, 13), (10, 6), (15, 6)]),
            Tab::Calls => {
                stroke(&[(1, 0), (14, 0), (14, 13), (1, 13), (1, 0)]);
                stroke(&[(1, 4), (14, 4)]);
                stroke(&[(6, 4), (6, 13)]);
            }
            Tab::Usage => {
                stroke(&[(0, 13), (15, 13)]);
                stroke(&[(3, 11), (3, 5)]);
                stroke(&[(7, 11), (7, 0)]);
                stroke(&[(11, 11), (11, 3)]);
            }
            Tab::Sessions => {
                stroke(&[
                    (1, 0),
                    (11, 0),
                    (11, 8),
                    (6, 8),
                    (2, 12),
                    (2, 8),
                    (1, 8),
                    (1, 0),
                ]);
                stroke(&[
                    (13, 3),
                    (15, 3),
                    (15, 11),
                    (12, 11),
                    (12, 13),
                    (9, 11),
                    (7, 11),
                ]);
            }
            Tab::Settings => {
                stroke(&[(0, 3), (15, 3)]);
                stroke(&[(0, 10), (15, 10)]);
                self.c.dot(x + 4, y + 1, 4, color);
                self.c.dot(x + 9, y + 8, 4, color);
            }
        }
    }
    fn scroll_thumb(
        &self,
        x: i32,
        top: i32,
        bottom: i32,
        count: usize,
        visible: usize,
        offset: usize,
    ) {
        if count <= visible || visible == 0 || bottom - top < 16 {
            return;
        }
        let track = bottom - top;
        let size = ((f64::from(track) * visible as f64 / count as f64) as i32).clamp(16, track);
        let fraction = offset.min(count - visible) as f64 / (count - visible) as f64;
        let y = top + (f64::from(track - size) * fraction) as i32;
        let color = blend(self.p.panel, self.p.subtle, 0.55);
        self.c.round([x, y, x + 3, y + size], 2, color, color);
    }
}

fn pulse(c: &Canvas, x: i32, y: i32, ink: u32) {
    c.line(
        &[
            (x, y),
            (x + 4, y),
            (x + 7, y - 6),
            (x + 10, y + 6),
            (x + 13, y - 2),
            (x + 15, y),
            (x + 18, y),
        ],
        ink,
        2,
    );
}

#[allow(clippy::too_many_arguments)]
pub fn draw_strip(
    dc: HDC,
    bounds: windows_sys::Win32::Foundation::RECT,
    dpi: u32,
    data: Option<&Snapshot>,
    dark: bool,
    demo: bool,
    hover: f64,
    pressed: bool,
) {
    let mut c = Canvas::new(dc, dpi);
    let (w, h) = (
        dip(bounds.right - bounds.left, dpi),
        dip(bounds.bottom - bounds.top, dpi),
    );
    let p = Palette::new(dark);
    let base = if dark { 0x26262a } else { 0xfafafc };
    c.fill([0, 0, w + 1, h + 1], base);
    let heat = if pressed { 1. } else { hover * 0.65 };
    let bg = blend(base, p.accent, 0.045 + heat * 0.115);
    c.round(
        [0, 0, w, h],
        8,
        bg,
        blend(base, p.accent, 0.12 + heat * 0.42),
    );
    let session = data.and_then(|d| d.session(d.active_session.as_deref()?));
    let speed = session
        .and_then(|s| s.message_tps)
        .map_or_else(|| "—".into(), |v| format!("{v:.1}"));
    let first = session
        .and_then(|s| s.turn_first_ms)
        .map_or_else(|| "—".into(), |ms| format!("{:.1}s", ms as f64 / 1000.));
    let context = session.and_then(|s| {
        let (used, window) = (s.context_tokens?, s.context_window?);
        (window > 0).then(|| used as f64 / window as f64)
    });
    let percent = context.map_or_else(|| "—".into(), |v| format!("{:.0}%", v * 100.));
    let cy = h / 2 + i32::from(pressed);
    let mut x = 9;
    if demo {
        c.text([x, 0, x + 26, h], "模拟", 11, p.accent, true, LEFT);
        x += 30;
    }
    let right = w - 19;
    let sw = c.text_width(&speed, 13, true) + 2;
    let fw = c.text_width(&first, 12, true) + 3;
    let cw = c.text_width(&percent, 12, true) + 3;
    let unit = if speed == "—" { 0 } else { 22 };
    let full = right - x >= sw + unit + fw + cw + 82;
    if full {
        pulse(&c, x, cy, p.accent);
        x += 25;
    }
    if right - x < sw + unit {
        if !demo {
            pulse(&c, (w - 18) / 2, cy, p.accent);
        }
        return;
    }
    c.text([x, 0, x + sw, h], &speed, 13, p.text, true, LEFT);
    x += sw;
    if unit > 0 && x + unit <= right {
        c.text([x, 0, x + unit, h], "t/s", 11, p.secondary, false, CENTER);
        x += unit;
    }
    let remaining = right - x;
    let n = if remaining >= fw + cw + 19 {
        2
    } else if remaining >= fw + 8 {
        1
    } else {
        0
    };
    let gap = if full { 17 } else { 2 };
    if n > 0 {
        let pad = (remaining - fw - if n == 2 { cw } else { 0 } - gap * n) / (2 * n);
        x += pad;
        c.fill([x, cy - 5, x + 1, cy + 6], blend(bg, p.secondary, 0.23));
        x += pad + 1;
        if full {
            c.round([x, cy - 5, x + 11, cy + 6], 6, bg, p.secondary);
            c.line(
                &[(x + 5, cy - 3), (x + 5, cy), (x + 8, cy + 1)],
                p.secondary,
                1,
            );
        }
        x += gap - 1;
        c.text([x, 0, x + fw, h], &first, 12, p.text, true, LEFT);
        if n == 2 {
            x += fw + pad;
            c.fill([x, cy - 5, x + 1, cy + 6], blend(bg, p.secondary, 0.23));
            if let Some(ratio) = context.filter(|_| full) {
                let l = right - cw - gap;
                c.round([l, cy - 4, l + 13, cy + 5], 3, bg, p.secondary);
                let used = (9. * ratio.clamp(0., 1.)).round() as i32;
                if used > 0 {
                    c.fill([l + 2, cy - 2, l + 2 + used, cy + 3], p.accent);
                }
            }
            c.text([right - cw, 0, right, h], &percent, 12, p.text, true, RIGHT);
        }
    }
    let dy = (hover * 2.).round() as i32;
    c.line(
        &[
            (w - 14, cy - 1 - dy),
            (w - 11, cy + 2 - dy),
            (w - 8, cy - 1 - dy),
        ],
        p.secondary,
        1,
    );
}

fn known(value: Option<u64>) -> String {
    value.map_or_else(|| "—".into(), compact)
}

fn compact(value: u64) -> String {
    let (n, unit) = match value {
        0..=999 => return value.to_string(),
        1_000..=999_999 => (value as f64 / 1_000.0, "k"),
        1_000_000..=999_999_999 => (value as f64 / 1_000_000.0, "M"),
        _ => (value as f64 / 1_000_000_000.0, "B"),
    };
    short(n, if unit == "k" { 1 } else { 2 }, unit)
}

fn short(value: f64, digits: usize, suffix: &str) -> String {
    let text = format!("{value:.digits$}");
    let number = if digits == 0 {
        text.as_str()
    } else {
        text.trim_end_matches('0').trim_end_matches('.')
    };
    format!("{number}{suffix}")
}

fn exact(value: Option<u64>) -> String {
    let Some(value) = value else {
        return "—".into();
    };
    let value = value.to_string();
    let mut output = String::with_capacity(value.len() * 4 / 3);
    for (index, digit) in value.bytes().enumerate() {
        if index > 0 && (value.len() - index) % 3 == 0 {
            output.push(',');
        }
        output.push(digit as char);
    }
    output
}

fn seconds(ms: Option<u64>) -> String {
    ms.map_or_else(|| "—".into(), |ms| format!("{:.2}s", ms as f64 / 1_000.0))
}
fn percent(value: Option<f64>) -> String {
    value.map_or_else(|| "—".into(), |v| short(v, 1, "%"))
}
fn dollars(value: Option<f64>) -> String {
    value.map_or_else(
        || "—".into(),
        |v| {
            if v >= 1.0 {
                format!("${v:.2}")
            } else if v > 0.0 && v < 0.001 {
                "<$0.001".into()
            } else {
                format!("${v:.3}")
            }
        },
    )
}
fn effort_name(effort: &str) -> &str {
    match effort {
        "" => "未记录",
        "minimal" => "Minimal",
        "low" => "Low",
        "medium" => "Medium",
        "high" => "High",
        "xhigh" => "XHigh",
        "persistent" => "持续",
        other => other,
    }
}
fn model_name(model: &str) -> &str {
    match model {
        "" => "未记录",
        "gpt-6.3-astra" | "gpt-6.3-astra-30-std" => "GPT-6.3 Astra",
        "gpt-6.2-sol" | "gpt-6.2-sol-30-std" => "GPT-6.2 Sol",
        "gpt-5.6-sol" => "GPT-5.6 Sol",
        other => other,
    }
}
fn profile(row: &Row) -> String {
    if row.effort.is_empty() {
        return model_name(&row.model).to_owned();
    }
    format!("{} ({})", model_name(&row.model), effort_name(&row.effort))
}
fn status_label(status: &str) -> &'static str {
    match status {
        "running" | "active" | "in_progress" | "进行中" => "进行中",
        "done" | "complete" | "completed" | "已完成" => "已完成",
        "failed" | "error" | "失败" => "失败",
        "aborted" | "cancelled" | "已中断" => "已中断",
        _ => "本地记录",
    }
}

pub fn clamp_scroll(dpi: u32, height: i32, data: &Snapshot, ui: &mut UiState) {
    // 位于起点时无需为限界再对历史数据做一次日期转换和分组。
    if ui.scroll == 0 && ui.facet_scroll == 0 {
        return;
    }
    if ui.tab == Tab::Calls {
        calls::clamp_scroll(dpi, height, data, ui);
    } else {
        pages::clamp_scroll(dip(height, dpi), data, ui);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::model::Facet;
    use std::ptr::null_mut;
    use windows_sys::Win32::Graphics::Gdi::*;

    struct Surface {
        _graphics: Graphics,
        dc: HDC,
        bitmap: HBITMAP,
        old: HGDIOBJ,
    }

    impl Surface {
        fn new(width: i32, height: i32) -> Self {
            unsafe {
                let dc = CreateCompatibleDC(null_mut());
                assert!(!dc.is_null());
                let mut pixels = null_mut();
                let info = BITMAPINFO {
                    bmiHeader: BITMAPINFOHEADER {
                        biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
                        biWidth: width,
                        biHeight: -height,
                        biPlanes: 1,
                        biBitCount: 32,
                        biCompression: BI_RGB,
                        ..Default::default()
                    },
                    ..Default::default()
                };
                let bitmap =
                    CreateDIBSection(dc, &info, DIB_RGB_COLORS, &mut pixels, null_mut(), 0);
                assert!(!bitmap.is_null());
                let old = SelectObject(dc, bitmap);
                assert!(!old.is_null());
                Self {
                    dc,
                    bitmap,
                    old,
                    _graphics: Graphics::start(),
                }
            }
        }
    }

    impl Drop for Surface {
        fn drop(&mut self) {
            unsafe {
                SelectObject(self.dc, self.old);
                DeleteObject(self.bitmap);
                DeleteDC(self.dc);
            }
        }
    }

    #[test]
    fn gdi_dashboard_uses_physical_hits_and_bounded_visible_rows() {
        let data = Snapshot::demo();
        let mut ui = UiState::default();
        ui.refresh(&data);
        for (dpi, w, h) in [(96, 660, 475), (120, 680, 655), (192, 823, 670)] {
            let width = gdi::px(w, dpi);
            let height = gdi::px(h, dpi);
            let surface = Surface::new(width, height);
            let hits = draw(surface.dc, width, height, dpi, &data, &ui);
            assert!(hits.iter().all(|hit| hit.rect[0] >= 0
                && hit.rect[1] >= 0
                && hit.rect[2] <= width
                && hit.rect[3] <= height));
            let rows = hits
                .iter()
                .filter(|hit| matches!(hit.action, Action::SelectRow(_)))
                .count();
            assert!(rows > 0 && rows < crate::model::PAGE_SIZE);
            let next = hits
                .iter()
                .rev()
                .find(|hit| hit.contains(gdi::px(w - 53, dpi), gdi::px(h - 37, dpi)));
            assert!(matches!(next.map(|hit| &hit.action), Some(Action::Page(1))));
            let light = unsafe { GetPixel(surface.dc, 1, 1) };
            ui.apply(Action::ToggleDark, &data);
            draw(surface.dc, width, height, dpi, &data, &ui);
            let dark = unsafe { GetPixel(surface.dc, 1, 1) };
            assert_ne!(dark, light);
            ui.apply(Action::ToggleDark, &data);
            ui.apply(Action::ToggleFacet(Facet::Source), &data);
            let modal_hits = draw(surface.dc, width, height, dpi, &data, &ui);
            assert!(modal_hits
                .iter()
                .any(|hit| matches!(hit.action, Action::Filter(Facet::Source, Some(_)))));
            let menu_dismiss = modal_hits
                .iter()
                .rev()
                .find(|hit| hit.contains(gdi::px(w - 53, dpi), gdi::px(h - 37, dpi)));
            assert!(matches!(
                menu_dismiss.map(|hit| &hit.action),
                Some(Action::CloseMenu)
            ));
            ui.apply(Action::CloseMenu, &data);
            ui.scroll = 999;
            clamp_scroll(dpi, height, &data, &mut ui);
            assert_eq!(ui.scroll as usize, crate::model::PAGE_SIZE - rows);
            ui.scroll = 0;
        }
    }
}
