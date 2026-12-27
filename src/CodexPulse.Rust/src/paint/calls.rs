use super::*;
use crate::model::{Facet, RoundGroup, Totals, ViewMode, PAGE_SIZE};
use std::collections::{BTreeMap, BTreeSet};

const ROW_TOP: i32 = CONTENT_TOP + 82;
const ROW_HEIGHT: i32 = 34;
const DETAIL_HEIGHT: i32 = 118;
const FOOTER_HEIGHT: i32 = 49;
const SUMMARY_ROW_TOP: i32 = ROW_TOP + 129;

fn table_bottom(height: i32, detail: bool) -> i32 {
    height - CONTENT_BOTTOM - if detail { DETAIL_HEIGHT + 8 } else { 0 }
}

fn visible_rows(height: i32, detail: bool) -> usize {
    ((table_bottom(height, detail) - FOOTER_HEIGHT - ROW_TOP) / ROW_HEIGHT).max(0) as usize
}

pub(super) fn clamp_scroll(dpi: u32, height: i32, data: &Snapshot, ui: &mut UiState) {
    let height = dip(height, dpi);
    if let Some(facet) = ui.open_facet {
        let count = data.facets(ui, facet).len() + 1;
        let (rows, cols, _) = facet_capacity(height, count, facet);
        ui.facet_scroll = ui
            .facet_scroll
            .clamp(0, count.saturating_sub(rows * cols) as i32);
        return;
    }
    let visible = visible_rows(height, ui.selected.is_some());
    let max = match ui.mode {
        ViewMode::Steps => {
            let count = data
                .filtered_count(ui)
                .saturating_sub(ui.page_start())
                .min(PAGE_SIZE);
            count.saturating_sub(visible)
        }
        ViewMode::Rounds => {
            let groups = data.page_rounds(ui);
            let expanded = ui.selected_round.as_ref().and_then(|(id, round)| {
                groups
                    .iter()
                    .find(|group| group.session_id == id && group.round == *round)
            });
            (groups.len() + expanded.map_or(0, |group| group.rows.len() + 1))
                .saturating_sub(visible)
        }
        ViewMode::Summary => {
            let groups: BTreeSet<_> = data
                .filtered(ui)
                .iter()
                .map(|row| (&row.model, &row.effort))
                .collect();
            groups
                .len()
                .saturating_sub(summary_visible(table_bottom(height, false)))
        }
    };
    ui.scroll = ui.scroll.clamp(0, max as i32);
}

#[derive(Clone, Copy)]
enum Line<'a> {
    Step(&'a Row),
    Round(&'a RoundGroup<'a>),
    StepHeader,
}

const STEP_HEADER: [&str; 3] = ["步骤", "速度 t/s", "首字"];
const ROUND_HEADER: [&str; 3] = ["轮次", "步数", "耗时"];

fn visible_header(lines: &[Line<'_>], rounds: bool) -> [&'static str; 3] {
    // 展开行的子表头滚出视口后，固定表头需要接替它。
    if !rounds {
        STEP_HEADER
    } else if !matches!(lines.first(), Some(Line::Step(_))) {
        ROUND_HEADER
    } else if lines.iter().any(|line| matches!(line, Line::Round(_))) {
        ["步骤 / 轮次", "速度/步数", "首字/耗时"]
    } else {
        STEP_HEADER
    }
}

impl Panel<'_> {
    pub(super) fn calls(&mut self) {
        let selected = self.ui.selected.as_ref().and_then(|key| self.data.row(key));
        let bottom = table_bottom(self.height, selected.is_some());
        let left = CONTENT_MARGIN;
        let right = self.width - left;
        self.card([left, CONTENT_TOP, right, bottom]);
        self.call_controls(left, right);
        let totals = self.data.totals(self.ui);
        let mut group_count = 0;
        let pages = match self.ui.mode {
            ViewMode::Steps => {
                let page: Vec<_> = self
                    .data
                    .page_rows(self.ui)
                    .into_iter()
                    .map(Line::Step)
                    .collect();
                self.call_grid(left, right, bottom, &page, false);
                totals
                    .count
                    .saturating_sub(self.ui.pending)
                    .div_ceil(PAGE_SIZE)
                    .max(1)
            }
            ViewMode::Rounds => {
                let groups = self.data.page_rounds(self.ui);
                group_count = self.data.round_count(self.ui);
                let mut page = Vec::with_capacity(PAGE_SIZE + 8);
                for group in &groups {
                    page.push(Line::Round(group));
                    if self.round_selected(group) {
                        page.push(Line::StepHeader);
                        page.extend(group.rows.iter().map(|row| Line::Step(row)));
                    }
                }
                self.call_grid(left, right, bottom, &page, true);
                group_count
                    .saturating_sub(self.ui.pending)
                    .div_ceil(PAGE_SIZE)
                    .max(1)
            }
            ViewMode::Summary => {
                self.call_summary(left, right, bottom, &self.data.filtered(self.ui), &totals);
                1
            }
        };
        self.call_footer(left, right, bottom, pages, group_count, &totals);
        if let Some(row) = selected {
            self.call_detail(row, left, right, bottom + 8);
        }
        if let Some(facet) = self.ui.open_facet {
            self.facet_menu(facet, right);
        }
    }
    fn call_controls(&mut self, left: i32, right: i32) {
        let top = CONTENT_TOP + 11;
        let start = left + 14;
        let segment_w = 66;
        self.c.round(
            [start, top, start + segment_w * 3, top + 32],
            9,
            self.p.rail,
            self.p.rail,
        );
        for (i, (mode, label)) in [
            (ViewMode::Rounds, "按轮"),
            (ViewMode::Steps, "按步"),
            (ViewMode::Summary, "汇总"),
        ]
        .into_iter()
        .enumerate()
        {
            let x = start + i as i32 * segment_w;
            self.button(
                [x + 2, top + 3, x + segment_w - 2, top + 29],
                label,
                self.ui.mode == mode,
                Action::Mode(mode),
            );
        }
        for facet in [Facet::Source, Facet::Model, Facet::Effort] {
            let bounds = facet_rect(facet, right);
            let [x, y, end, h] = bounds;
            let action = Action::ToggleFacet(facet);
            let value = match facet {
                Facet::Source => &self.ui.source,
                Facet::Model => &self.ui.model,
                Facet::Effort => &self.ui.effort,
            };
            let open = self.ui.open_facet == Some(facet);
            let active = value.is_some() || open;
            let intensity = if active { 1.0 } else { self.heat(&action) };
            let ink = blend(self.p.secondary, self.p.accent, intensity);
            let desc = value.as_ref().map_or_else(
                || facet_all(facet).to_owned(),
                |value| self.facet_label(facet, value),
            );
            let border = blend(self.p.line, self.p.accent, 0.5 * intensity);
            let base = if active { self.p.select } else { self.p.panel };
            self.c
                .round(bounds, 7, self.interactive(bounds, &action, base), border);
            self.c
                .text([x + 9, y, end - 22, h], &desc, 13, ink, active, LEFT);
            let mid = (y + h) / 2;
            let dir = if open { -1 } else { 1 };
            self.c.line(
                &[
                    (end - 17, mid - dir),
                    (end - 13, mid + 3 * dir),
                    (end - 9, mid - dir),
                ],
                ink,
                1,
            );
            self.hit(bounds, action);
        }
    }
    fn call_grid(&mut self, left: i32, right: i32, bottom: i32, rows: &[Line<'_>], rounds: bool) {
        let edges = columns(left + 20, right - 12);
        let visible = visible_rows(self.height, self.ui.selected.is_some());
        let offset = (self.ui.scroll.max(0) as usize).min(rows.len().saturating_sub(visible));
        let viewport = &rows[offset..(offset + visible).min(rows.len())];
        self.c.fill(
            [left + 1, ROW_TOP - 30, right - 1, ROW_TOP],
            self.p.alternate,
        );
        self.grid_header(&edges, ROW_TOP - 28, visible_header(viewport, rounds));
        self.c
            .fill([left + 1, ROW_TOP - 1, right - 1, ROW_TOP], self.p.line);
        let separator = blend(self.p.panel, self.p.line, 0.65);
        for (i, row) in viewport.iter().enumerate() {
            let index_in_view = i as i32;
            let height = (bottom - FOOTER_HEIGHT - ROW_TOP - 3).max(ROW_HEIGHT * visible as i32);
            let y = ROW_TOP + index_in_view * height / visible as i32;
            let next = ROW_TOP + (index_in_view + 1) * height / visible as i32;
            let bounds = [left + 1, y, right - 1, next];
            let (action, active) = match row {
                Line::Step(row) => {
                    let key = row.key();
                    let selected = self.ui.selected.as_ref() == Some(&key);
                    (Action::SelectRow(key), selected)
                }
                Line::Round(group) => (
                    Action::SelectRound(group.session_id.to_owned(), group.round),
                    self.round_selected(group),
                ),
                Line::StepHeader => {
                    self.c.fill(bounds, self.p.alternate);
                    self.grid_header(&edges, (y + next - 25) / 2, STEP_HEADER);
                    continue;
                }
            };
            let base = if active { self.p.select } else { self.p.panel };
            let fill = self.interactive(bounds, &action, base);
            if fill != self.p.panel {
                self.c.fill(bounds, fill);
            }
            if active {
                self.c.fill([left + 1, y, left + 4, next], self.p.accent);
            } else if i + 1 < viewport.len() {
                self.c
                    .fill([edges[0], next - 1, right - 16, next], separator);
            }
            self.hit(bounds, action);
            match row {
                Line::Step(row) => self.step_row(row, &edges, bounds, active),
                Line::Round(group) => self.round_row(group, &edges, bounds, active),
                Line::StepHeader => unreachable!(),
            }
        }
        self.scroll_thumb(
            right - 6,
            ROW_TOP,
            bottom - FOOTER_HEIGHT - 6,
            rows.len(),
            visible,
            offset,
        );
        if rows.is_empty() {
            let filtered = self.ui.flagged
                || self.ui.model.is_some()
                || self.ui.effort.is_some()
                || self.ui.source.is_some();
            let message = if filtered {
                "当前筛选没有匹配的调用"
            } else {
                "暂无调用记录"
            };
            let note = if filtered {
                "修改筛选条件后重新查看。"
            } else {
                self.data.notice.as_str()
            }
            .to_owned();
            self.empty(
                [left, ROW_TOP, right, bottom - FOOTER_HEIGHT],
                message,
                &note,
            );
        }
    }
    fn grid_header(&mut self, edges: &[i32; 10], y: i32, [id, count, time]: [&str; 3]) {
        let labels = [
            id,
            "模型 / 档位",
            count,
            time,
            "输入",
            "思考",
            "正文",
            "缓存",
            "费用",
        ];
        for (i, label) in labels.into_iter().enumerate() {
            let size = if matches!(i, 2 | 3)
                && self.c.text_width(label, 12, false) > edges[i + 1] - edges[i] - 5
            {
                10
            } else {
                12
            };
            self.c.text(
                [edges[i], y, edges[i + 1] - 5, y + 25],
                label,
                size,
                self.p.secondary,
                false,
                if i < 2 { LEFT } else { RIGHT },
            );
        }
    }
    fn step_row(&mut self, row: &Row, edges: &[i32; 10], bounds: [i32; 4], active: bool) {
        let y = bounds[1];
        let h = bounds[3];
        let cost = row.cost();
        let cache = row.cache_pct();
        let warning =
            cache.is_some_and(|value| value < 30.0) || cost.is_some_and(|value| value >= 0.30);
        let source = self.data.source_label(&row.session_id);
        let primary = source == "主会话";
        let badge = if primary { "主" } else { &source };
        let badge_w = if primary {
            19
        } else {
            self.c.text_width(badge, 12, true) + 7
        };
        let x = edges[0];
        if row.flagged() {
            self.c.dot(
                x - 6,
                (y + h) / 2 - 2,
                4,
                if warning { self.p.red } else { self.p.amber },
            );
        }
        let mid = (h + y) / 2;
        if !primary || active {
            let tint = if primary {
                self.p.primary_badge
            } else {
                self.p.child_badge
            };
            self.c
                .round([x, mid - 9, x + badge_w, mid + 9], 4, tint, tint);
        }
        self.c.text(
            [x, y, x + badge_w, h],
            badge,
            12,
            if !primary {
                self.p.child_ink
            } else if active {
                self.p.accent
            } else {
                self.p.secondary
            },
            !primary || active,
            CENTER,
        );
        let id_left = x + badge_w + 4;
        let id_right = edges[1] - 3;
        let id = format!("#{}", row.step);
        let size = (10..=13)
            .rev()
            .find(|&size| self.c.text_width(&id, size, true) <= id_right - id_left)
            .unwrap_or(10);
        self.c.text(
            [id_left, y, id_right, h],
            &id,
            size,
            if active { self.p.accent } else { self.p.text },
            true,
            LEFT,
        );
        self.model_cell(row, [edges[1], y, edges[2] - 5, h]);
        let speed = row.speed();
        let speed_text = speed.map_or_else(|| "—".into(), |v| format!("{v:.1}"));
        let items = [
            (speed_text, self.p.accent, true),
            (
                seconds(row.first_ms),
                if row.first_ms.is_some_and(|v| v > 8000) {
                    self.p.amber
                } else {
                    self.p.text
                },
                false,
            ),
            (known(row.input), self.p.text, false),
            (known(row.reasoning), self.p.purple, false),
            (known(row.body()), self.p.text, false),
            (percent(cache), self.cache_color(cache), true),
            (dollars(cost), self.fee_color(cost), true),
        ];
        self.number_cells(edges, y, h, items);
    }
    fn model_cell(&mut self, row: &Row, bounds: [i32; 4]) {
        let [x, y, right, h] = bounds;
        let effort = effort_name(&row.effort);
        let name = model_name(&row.model);
        let model_w = self.c.text_width(name, 13, true);
        let width = right - x;
        if row.effort.is_empty() {
            let size = if model_w <= width { 13 } else { 12 };
            self.c.text(bounds, name, size, self.p.text, true, LEFT);
        } else if model_w + 8 + self.c.text_width(effort, 12, false) <= width {
            self.c.text(bounds, name, 13, self.p.text, true, LEFT);
            self.c.text(
                [x + model_w + 8, y, right, h],
                effort,
                12,
                self.p.secondary,
                false,
                LEFT,
            );
        } else {
            // 长名称时分成两行，档位始终有独立的空间。
            let mid = (h + y) / 2;
            self.c.text(
                [x, mid - 16, right, mid + 2],
                name,
                12,
                self.p.text,
                true,
                LEFT,
            );
            self.c.text(
                [x, mid, right, mid + 16],
                effort,
                11,
                self.p.secondary,
                false,
                LEFT,
            );
        }
    }
    fn round_selected(&self, group: &RoundGroup<'_>) -> bool {
        self.ui
            .selected_round
            .as_ref()
            .is_some_and(|(id, round)| id == group.session_id && *round == group.round)
    }
    fn round_row(
        &mut self,
        group: &RoundGroup<'_>,
        edges: &[i32; 10],
        bounds: [i32; 4],
        active: bool,
    ) {
        let y = bounds[1];
        let h = bounds[3];
        let x = edges[0];
        let middle = (y + h) / 2;
        let source = self.data.source_label(group.session_id);
        let primary = source == "主会话";
        let source = if primary { "主" } else { &source };
        let ink = if primary {
            self.p.accent
        } else {
            self.p.child_ink
        };
        if active {
            self.c.line(
                &[(x, middle - 2), (x + 4, middle + 2), (x + 8, middle - 2)],
                ink,
                1,
            );
        } else {
            self.c.line(
                &[(x + 2, middle - 4), (x + 6, middle), (x + 2, middle + 4)],
                ink,
                1,
            );
        }
        let id = format!("{} #{}", source, group.round);
        let size = self.fit_size(&id, edges[1] - x - 15, 13, true);
        self.c
            .text([x + 12, y, edges[1] - 3, h], &id, size, ink, true, LEFT);
        let profiles: BTreeSet<_> = group
            .rows
            .iter()
            .map(|row| (&row.model, &row.effort))
            .collect();
        if profiles.len() == 1 {
            self.model_cell(group.rows[0], [edges[1], y, edges[2] - 5, h]);
        } else {
            self.c.text(
                [edges[1], y, edges[2] - 5, h],
                &format!("{} 种模型 / 档位", profiles.len()),
                13,
                self.p.text,
                false,
                LEFT,
            );
        }
        let t = &group.totals;
        let cost = cost_total(t);
        self.number_cells(
            edges,
            y,
            h,
            [
                (t.count.to_string(), self.p.text, true),
                // 逐步计时来自单步，轮次耗时只有独立轮次数据才能显示。
                ("—".into(), self.p.subtle, false),
                (
                    known(all_known(t.input, t.input_known, t.count)),
                    self.p.text,
                    false,
                ),
                (
                    known(all_known(t.reasoning, t.reasoning_known, t.count)),
                    self.p.purple,
                    false,
                ),
                (known(t.body()), self.p.text, false),
                (
                    percent(t.cache_pct()),
                    self.cache_color(t.cache_pct()),
                    true,
                ),
                (cost, self.fee_color(t.cost()), true),
            ],
        );
    }
    fn fit_size(&mut self, text: &str, width: i32, size: i32, bold: bool) -> i32 {
        (11..=size)
            .rev()
            .find(|&n| self.c.text_width(text, n, bold) <= width)
            .unwrap_or(10)
    }
    fn number_cells(&mut self, edges: &[i32; 10], y: i32, h: i32, items: [(String, u32, bool); 7]) {
        for (i, (value, color, bold)) in items.into_iter().enumerate() {
            let width = edges[i + 3] - edges[i + 2] - 5;
            let size = if value.len() > 4 {
                self.fit_size(&value, width, 13, bold)
            } else {
                13
            };
            self.c.text(
                [edges[i + 2], y, edges[i + 3] - 5, h],
                &value,
                size,
                if value == "—" { self.p.subtle } else { color },
                bold,
                RIGHT,
            );
        }
    }
    fn cache_color(&self, cache: Option<f64>) -> u32 {
        match cache {
            Some(v) if v >= 85.0 => self.p.green,
            Some(v) if v >= 60.0 => self.p.blue,
            Some(v) if v >= 30.0 => self.p.amber,
            Some(_) => self.p.red,
            None => self.p.subtle,
        }
    }
    fn fee_color(&self, cost: Option<f64>) -> u32 {
        match cost {
            Some(v) if v >= 0.30 => self.p.red,
            Some(v) if v >= 0.15 => self.p.amber,
            Some(_) => self.p.text,
            None => self.p.subtle,
        }
    }
    fn call_footer(
        &mut self,
        left: i32,
        right: i32,
        bottom: i32,
        pages: usize,
        groups: usize,
        totals: &Totals,
    ) {
        let y = bottom - FOOTER_HEIGHT;
        self.c.fill([left + 1, y, right - 1, y + 1], self.p.line);
        let rail = [left + 14, y + 9, left + 129, bottom - 8];
        self.c.round(rail, 8, self.p.rail, self.p.rail);
        self.button(
            [rail[0] + 2, rail[1] + 2, rail[0] + 56, rail[3] - 2],
            "全部",
            !self.ui.flagged,
            if self.ui.flagged {
                Action::ToggleFlagged
            } else {
                Action::CloseMenu
            },
        );
        self.button(
            [rail[0] + 58, rail[1] + 2, rail[2] - 2, rail[3] - 2],
            "仅异常",
            self.ui.flagged,
            if self.ui.flagged {
                Action::CloseMenu
            } else {
                Action::ToggleFlagged
            },
        );
        let count = exact(Some(totals.count as u64));
        let label = if self.ui.mode == ViewMode::Rounds {
            format!("{} 轮 · {count} 步", exact(Some(groups as u64)))
        } else {
            format!("共 {count} 步")
        };
        let middle = [
            left + if self.ui.pending > 0 { 239 } else { 135 },
            y,
            if self.ui.mode == ViewMode::Summary {
                right - 14
            } else {
                right - 148
            },
            bottom,
        ];
        let detail = if self.ui.mode == ViewMode::Summary {
            label
        } else {
            format!("{label}   ·   预估 {}", cost_total(totals))
        };
        let size = self.fit_size(&detail, middle[2] - middle[0], 13, false);
        self.c
            .text(middle, &detail, size, self.p.secondary, false, CENTER);
        if self.ui.mode != ViewMode::Summary {
            let old = [right - 143, y + 8, right - 112, bottom - 8];
            let next = [right - 46, y + 8, right - 15, bottom - 8];
            self.page_button(old, false, self.ui.page > 0);
            self.page_button(next, true, self.ui.page + 1 < pages);
            self.c.text(
                [old[2], y, next[0], bottom],
                &format!("{} / {}", self.ui.page + 1, pages),
                13,
                self.p.text,
                true,
                CENTER,
            );
        }
        if self.ui.pending > 0 {
            let bounds = [left + 139, y + 9, left + 234, bottom - 8];
            let fill = self.interactive(bounds, &Action::Latest, self.p.select);
            self.c.round(bounds, 7, fill, fill);
            self.c.text(
                bounds,
                &format!("{} 条新记录", self.ui.pending),
                12,
                self.p.accent,
                true,
                CENTER,
            );
            self.hit(bounds, Action::Latest);
        }
    }
    fn page_button(&mut self, bounds: [i32; 4], next: bool, enabled: bool) {
        let x = (bounds[0] + bounds[2]) / 2;
        let y = (bounds[1] + bounds[3]) / 2;
        let ink = if enabled {
            self.p.text
        } else {
            blend(self.p.rail, self.p.subtle, 0.5)
        };
        let dx = if next { 1 } else { -1 };
        if enabled {
            let fill = self.interactive(bounds, &Action::Page(dx), self.p.alternate);
            self.c.round(bounds, 7, fill, self.p.line);
        }
        self.c.line(
            &[(x - 2 * dx, y - 5), (x + 3 * dx, y), (x - 2 * dx, y + 5)],
            ink,
            2,
        );
        if enabled {
            self.hit(bounds, Action::Page(dx));
        }
    }
    fn call_detail(&mut self, row: &Row, left: i32, right: i32, top: i32) {
        let bottom = top + DETAIL_HEIGHT;
        self.card([left, top, right, bottom]);
        self.c
            .fill([left + 1, top + 12, left + 4, top + 29], self.p.accent);
        let time = chrono::DateTime::from_timestamp_millis(row.timestamp_ms)
            .filter(|_| row.timestamp_ms > 0)
            .map_or_else(
                || "—".into(),
                |t| {
                    t.with_timezone(&chrono::Local)
                        .format("%H:%M:%S")
                        .to_string()
                },
            );
        let title = format!(
            "{} #{}  ·  {time}  ·  {}",
            self.data.source_label(&row.session_id),
            row.step,
            profile(row)
        );
        let size = self.fit_size(&title, right - left - 194, 14, true);
        self.c.text(
            [left + 16, top + 6, right - 178, top + 32],
            &title,
            size,
            self.p.text,
            true,
            LEFT,
        );
        self.c.text(
            [right - 175, top + 6, right - 45, top + 32],
            &format!("本步耗时  {}", seconds(row.duration_ms)),
            12,
            self.p.secondary,
            true,
            RIGHT,
        );
        let close = [right - 36, top + 5, right - 8, top + 33];
        let fill = self.interactive(close, &Action::CloseDetail, self.p.rail);
        self.c.round(close, 7, fill, fill);
        let center = (right - 22, top + 19);
        for d in [-4, 4] {
            self.c.line(
                &[(center.0 - 4, center.1 - d), (center.0 + 4, center.1 + d)],
                self.p.secondary,
                1,
            );
        }
        self.hit(close, Action::CloseDetail);
        let output_ms = row
            .duration_ms
            .zip(row.first_ms)
            .and_then(|(duration, first)| duration.checked_sub(first));
        let first_label = format!("首字 {}", seconds(row.first_ms));
        let output_label = format!("输出 {}", seconds(output_ms));
        let second = left + 40 + self.c.text_width(&first_label, 12, false);
        let rail_start = second + 25 + self.c.text_width(&output_label, 12, false);
        let rail_end = right - 120;
        let bar_y = top + 44;
        self.c.dot(left + 16, bar_y - 1, 6, self.p.blue);
        self.c.text(
            [left + 27, top + 33, second - 2, top + 59],
            &first_label,
            12,
            self.p.text,
            false,
            LEFT,
        );
        self.c.dot(second, bar_y - 1, 6, self.p.accent);
        self.c.text(
            [second + 11, top + 33, rail_start - 6, top + 59],
            &output_label,
            12,
            self.p.text,
            false,
            LEFT,
        );
        self.c.round(
            [rail_start, bar_y - 1, rail_end, bar_y + 5],
            3,
            self.p.rail,
            self.p.rail,
        );
        if let (Some(duration), Some(first), Some(_)) = (
            row.duration_ms.filter(|&ms| ms > 0),
            row.first_ms,
            output_ms,
        ) {
            let split = rail_start
                + ((rail_end - rail_start) as f64 * (first as f64 / duration as f64)) as i32;
            self.c.round(
                [rail_start, bar_y - 1, split, bar_y + 5],
                3,
                self.p.blue,
                self.p.blue,
            );
            self.c.round(
                [split, bar_y - 1, rail_end, bar_y + 5],
                3,
                self.p.accent,
                self.p.accent,
            );
        }
        let speed = row
            .speed()
            .map_or_else(|| "—".into(), |v| format!("{v:.1} tok/s"));
        self.c.text(
            [rail_end + 6, top + 33, right - 14, top + 59],
            &speed,
            13,
            self.p.accent,
            true,
            RIGHT,
        );
        let cost = row.cost();
        let fields = [
            ("输入", exact(row.input), self.p.text),
            ("含缓存", exact(row.cached), self.p.text),
            ("总输出", exact(row.output), self.p.text),
            ("思考", exact(row.reasoning), self.p.purple),
            ("正文", exact(row.body()), self.p.text),
            ("预估费用", dollars(cost), self.fee_color(cost)),
        ];
        let span = (right - left - 30) / 6;
        self.c
            .fill([left + 16, top + 60, right - 16, top + 61], self.p.line);
        for (i, (label, value, ink)) in fields.into_iter().enumerate() {
            let x = left + 16 + span * i as i32;
            self.c.text(
                [x, top + 65, x + span - 4, top + 87],
                label,
                12,
                self.p.secondary,
                false,
                LEFT,
            );
            let size = self.fit_size(&value, span - 4, 17, true);
            self.c.text(
                [x, top + 83, x + span - 4, top + 109],
                &value,
                size,
                ink,
                true,
                LEFT,
            );
        }
    }
    fn facet_label(&self, facet: Facet, value: &str) -> String {
        match facet {
            Facet::Source => self.data.source_label(value),
            Facet::Model => model_name(value).to_owned(),
            Facet::Effort => effort_name(value).to_owned(),
        }
    }
    fn facet_menu(&mut self, facet: Facet, right: i32) {
        let options = self.data.facets(self.ui, facet);
        self.hit([0, 0, self.width, self.height], Action::CloseMenu);
        let button = facet_rect(facet, right);
        for control in [Facet::Source, Facet::Model, Facet::Effort] {
            self.hit(facet_rect(control, right), Action::ToggleFacet(control));
        }
        let top = button[3] + 5;
        let row_h = 27;
        let (rows, cols, has_more) = facet_capacity(self.height, options.len() + 1, facet);
        let col_w = if facet == Facet::Model { 284 } else { 141 };
        let span = col_w * cols as i32;
        let left = button[0].min(right - span - 9);
        let bottom = top + rows as i32 * row_h + if has_more { 38 } else { 10 };
        for (d, strength) in [(3, 0.04), (2, 0.07), (1, 0.11)] {
            let shade = blend(self.p.panel, self.p.text, strength);
            self.c.round(
                [left - d, top, left + span + 8 + d, bottom + d + 2],
                10,
                shade,
                shade,
            );
        }
        self.c.round(
            [left, top, left + span + 8, bottom],
            9,
            self.p.panel,
            self.p.choice_line,
        );
        let selected = match facet {
            Facet::Source => &self.ui.source,
            Facet::Model => &self.ui.model,
            Facet::Effort => &self.ui.effort,
        };
        let capacity = rows * cols;
        let offset = (self.ui.facet_scroll.max(0) as usize)
            .min((options.len() + 1).saturating_sub(capacity));
        let items = std::iter::once((None, 0))
            .chain(options.iter().map(|(key, count)| (Some(key), *count)));
        for (index, (key, count)) in items.skip(offset).take(capacity).enumerate() {
            let x = left + 4 + (index / rows) as i32 * col_w;
            let y = top + 5 + (index % rows) as i32 * row_h;
            let active = key == selected.as_ref();
            let bounds = [x + 1, y, x + col_w - 1, y + row_h];
            let action = Action::Filter(facet, key.cloned());
            let base = if active { self.p.select } else { self.p.panel };
            let fill = self.interactive(bounds, &action, base);
            if fill != self.p.panel {
                self.c.round(bounds, 6, fill, fill);
            }
            if active {
                self.c.line(
                    &[(x + 7, y + 13), (x + 10, y + 16), (x + 16, y + 10)],
                    self.p.accent,
                    2,
                );
            }
            let label = key.map_or_else(
                || facet_all(facet).to_owned(),
                |key| self.facet_label(facet, key),
            );
            let ink = if active { self.p.accent } else { self.p.text };
            let size = self.fit_size(&label, col_w - 66, 13, active);
            self.c.text(
                [x + 22, y, x + col_w - 44, y + row_h],
                &label,
                size,
                ink,
                active,
                LEFT,
            );
            if key.is_some() {
                self.c.text(
                    [x + col_w - 43, y, x + col_w - 8, y + row_h],
                    &compact(count as u64),
                    11,
                    self.p.subtle,
                    false,
                    RIGHT,
                );
            }
            self.hit(bounds, action);
        }
        if has_more {
            let left_button = [left + 5, bottom - 29, left + span / 2, bottom - 4];
            let right_button = [
                left + span / 2 + 2,
                bottom - 29,
                left + span + 4,
                bottom - 4,
            ];
            if offset > 0 {
                self.button(
                    left_button,
                    "向上查看更多",
                    true,
                    Action::Scroll(-(rows as i32)),
                );
            }
            if offset + capacity < options.len() + 1 {
                self.button(
                    right_button,
                    "向下查看更多",
                    true,
                    Action::Scroll(rows as i32),
                );
            }
        }
    }
}

fn columns(left: i32, right: i32) -> [i32; 10] {
    let scope = right - left;
    [0, 13, 37, 47, 57, 66, 73, 80, 90, 100].map(|part| left + scope * part / 100)
}

fn facet_all(facet: Facet) -> &'static str {
    match facet {
        Facet::Source => "全部来源",
        Facet::Model => "全部模型",
        Facet::Effort => "全部档位",
    }
}

fn facet_rect(facet: Facet, right: i32) -> [i32; 4] {
    let start = CONTENT_TOP + 11;
    let end = right - 14;
    let model_w = (right - CONTENT_MARGIN - 470).clamp(116, 248);
    match facet {
        Facet::Source => [end - 204 - model_w, start, end - 110 - model_w, start + 32],
        Facet::Model => [end - 102 - model_w, start, end - 102, start + 32],
        Facet::Effort => [end - 94, start, end, start + 32],
    }
}

pub(super) fn all_known(value: u64, known: usize, count: usize) -> Option<u64> {
    (count > 0 && known == count).then_some(value)
}

pub(super) fn cost_total(totals: &Totals) -> String {
    let value = dollars(totals.cost());
    if totals.priced > 0 && totals.missing() > 0 {
        format!("{value}*")
    } else {
        value
    }
}

impl Panel<'_> {
    fn call_summary(&mut self, left: i32, right: i32, bottom: i32, rows: &[&Row], totals: &Totals) {
        if rows.is_empty() {
            self.empty(
                [left, ROW_TOP, right, bottom - FOOTER_HEIGHT],
                "暂无匹配的调用",
                "修改筛选条件后重新查看。",
            );
            return;
        }
        let x = left + 16;
        let end = right - 17;
        let span = (end - x + 12) / 4;
        let input = all_known(totals.input, totals.input_known, totals.count);
        let output = all_known(totals.output, totals.output_known, totals.count);
        let token_count = input.zip(output).map(|(a, b)| a.saturating_add(b));
        self.c.gradient(
            [left + 1, ROW_TOP - 30, right - 1, ROW_TOP + 58],
            blend(self.p.panel, self.p.select, 0.52),
            self.p.panel,
        );
        let stats = [
            (
                "预估费用",
                cost_total(totals),
                if totals.missing() > 0 {
                    format!("{} 步未定价", totals.missing())
                } else {
                    "全部已计价".to_owned()
                },
                self.p.accent,
            ),
            (
                "调用次数",
                exact(Some(totals.count as u64)),
                format!(
                    "思考 {}",
                    known(all_known(
                        totals.reasoning,
                        totals.reasoning_known,
                        totals.count
                    ))
                ),
                self.p.text,
            ),
            (
                "总 Token",
                known(token_count),
                format!("输出 {}", known(output)),
                self.p.text,
            ),
            (
                "缓存命中率",
                percent(totals.cache_pct()),
                format!(
                    "命中 {}",
                    known(all_known(totals.cached, totals.cache_known, totals.count))
                ),
                self.p.blue,
            ),
        ];
        for (index, (name, value, note, ink)) in stats.into_iter().enumerate() {
            let at = x + span * index as i32;
            if index > 0 {
                self.c
                    .fill([at - 13, ROW_TOP - 13, at - 12, ROW_TOP + 44], self.p.line);
            }
            let cap = at + span - 17;
            let size = self.fit_size(&value, cap - at, 24, true);
            self.c.text(
                [at, ROW_TOP - 21, cap, ROW_TOP + 1],
                name,
                13,
                self.p.secondary,
                false,
                LEFT,
            );
            self.c.text(
                [at, ROW_TOP - 3, cap, ROW_TOP + 34],
                &value,
                size,
                ink,
                true,
                LEFT,
            );
            self.c.text(
                [at, ROW_TOP + 30, cap, ROW_TOP + 52],
                &note,
                12,
                self.p.secondary,
                false,
                LEFT,
            );
        }
        let mut groups = BTreeMap::new();
        for row in rows {
            let group = groups
                .entry((row.model.as_str(), row.effort.as_str()))
                .or_insert_with(|| (Totals::default(), *row));
            group.0.add(row);
        }
        let mut groups: Vec<_> = groups.into_values().collect();
        groups.sort_by(|(a, _), (b, _)| b.usd.total_cmp(&a.usd).then(b.count.cmp(&a.count)));
        self.c.text(
            [x, ROW_TOP + 59, end - 100, ROW_TOP + 84],
            if totals.missing() > 0 {
                "已计价费用构成"
            } else {
                "费用构成"
            },
            15,
            self.p.text,
            true,
            LEFT,
        );
        self.c.text(
            [end - 143, ROW_TOP + 59, end, ROW_TOP + 84],
            &format!("{} 组模型与档位", groups.len()),
            13,
            self.p.secondary,
            false,
            RIGHT,
        );
        let bar = [x, ROW_TOP + 87, end, ROW_TOP + 95];
        self.c.round(bar, 4, self.p.rail, self.p.rail);
        let mut consumed = 0.0;
        if totals.usd > 0.0 {
            for (i, (group, _)) in groups.iter().enumerate() {
                let start = x + ((end - x) as f64 * consumed / totals.usd).round() as i32;
                consumed += group.usd;
                let stop = x + ((end - x) as f64 * consumed / totals.usd).round() as i32;
                let color = CHART_COLORS[i % CHART_COLORS.len()];
                if stop > start {
                    self.c.gradient(
                        [start, bar[1], stop.min(end), bar[3]],
                        blend(color, self.p.panel, 0.13),
                        color,
                    );
                }
            }
        }
        let edges = [0, 36, 45, 58, 68, 78, 90, 100].map(|p| x + (end - x) * p / 100);
        let head_y = ROW_TOP + 102;
        self.c.fill(
            [left + 1, head_y, right - 1, SUMMARY_ROW_TOP],
            self.p.alternate,
        );
        for (i, label) in [
            "模型 / 档位",
            "调用",
            "输入",
            "思考",
            "正文",
            "费用",
            "占比",
        ]
        .into_iter()
        .enumerate()
        {
            self.c.text(
                [edges[i], head_y, edges[i + 1] - 5, head_y + 28],
                label,
                12,
                self.p.secondary,
                false,
                if i == 0 { LEFT } else { RIGHT },
            );
        }
        let row_top = SUMMARY_ROW_TOP;
        let visible = summary_visible(bottom);
        let row_bottom = row_top + groups.len().min(visible) as i32 * ROW_HEIGHT;
        let offset = (self.ui.scroll.max(0) as usize).min(groups.len().saturating_sub(visible));
        for (i, (group, row)) in groups.iter().enumerate().skip(offset).take(visible) {
            let y = row_top + (i - offset) as i32 * ROW_HEIGHT;
            if i > offset {
                self.c
                    .fill([x, y, end, y + 1], blend(self.p.panel, self.p.line, 0.65));
            }
            self.c
                .dot(x, y + 13, 8, CHART_COLORS[i % CHART_COLORS.len()]);
            self.model_cell(row, [x + 14, y, edges[1] - 4, y + 34]);
            self.summary_values(&edges, group, totals.usd, y, false);
        }
        if row_bottom + 34 < bottom - FOOTER_HEIGHT && row_bottom >= head_y + 16 {
            self.c.fill(
                [left + 1, row_bottom, right - 1, row_bottom + 35],
                self.p.alternate,
            );
            self.c.fill(
                [left + 1, row_bottom, right - 1, row_bottom + 1],
                self.p.line,
            );
            self.c.text(
                [x, row_bottom + 2, edges[1] - 5, row_bottom + 34],
                "合计",
                14,
                self.p.text,
                true,
                LEFT,
            );
            self.summary_values(&edges, totals, totals.usd, row_bottom, true);
        }
        self.scroll_thumb(
            right - 6,
            row_top,
            row_bottom,
            groups.len(),
            visible,
            offset,
        );
    }
    fn summary_values(&mut self, edges: &[i32; 8], total: &Totals, usd: f64, y: i32, bold: bool) {
        let share = (usd > 0.0 && total.priced > 0).then(|| total.usd / usd * 100.0);
        for (i, (value, ink)) in [
            (exact(Some(total.count as u64)), self.p.text),
            (
                known(all_known(total.input, total.input_known, total.count)),
                self.p.text,
            ),
            (
                known(all_known(
                    total.reasoning,
                    total.reasoning_known,
                    total.count,
                )),
                self.p.purple,
            ),
            (known(total.body()), self.p.text),
            (cost_total(total), self.p.text),
            (percent(share), self.p.secondary),
        ]
        .into_iter()
        .enumerate()
        {
            let strong = bold || i == 4;
            let size = self.fit_size(&value, edges[i + 2] - edges[i + 1] - 5, 13, strong);
            self.c.text(
                [edges[i + 1], y, edges[i + 2] - 5, y + ROW_HEIGHT],
                &value,
                size,
                ink,
                strong,
                RIGHT,
            );
        }
    }
}

fn facet_capacity(height: i32, count: usize, facet: Facet) -> (usize, usize, bool) {
    let top = CONTENT_TOP + 48;
    let max_rows = ((height - top - CONTENT_BOTTOM - FOOTER_HEIGHT - 12) / 27).max(1) as usize;
    let cols = count
        .div_ceil(max_rows)
        .clamp(1, if facet == Facet::Model { 2 } else { 4 });
    let more = count > cols * max_rows;
    let rows = if more {
        max_rows.saturating_sub(1).max(1)
    } else {
        count.min(max_rows)
    };
    (rows, cols, more)
}

fn summary_visible(bottom: i32) -> usize {
    ((bottom - FOOTER_HEIGHT - 39 - SUMMARY_ROW_TOP) / ROW_HEIGHT).max(0) as usize
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn filters_and_selected_rows_fit_the_smallest_window() {
        let right = 660 - CONTENT_MARGIN;
        let start = CONTENT_MARGIN + 14 + 3 * 66;
        let source = facet_rect(Facet::Source, right);
        let model = facet_rect(Facet::Model, right);
        let effort = facet_rect(Facet::Effort, right);
        assert!(start < source[0] && source[2] < model[0] && model[2] < effort[0]);
        for facet in [Facet::Source, Facet::Model, Facet::Effort] {
            for count in [1, 11, 32, 64, 1000] {
                let (rows, cols, more) = facet_capacity(475, count, facet);
                let bottom =
                    facet_rect(facet, right)[3] + 5 + rows as i32 * 27 + if more { 38 } else { 10 };
                assert!(bottom <= 475 - CONTENT_BOTTOM - FOOTER_HEIGHT);
                assert_eq!(more, rows * cols < count);
            }
        }
        assert!(visible_rows(475, true) >= 3);
        assert!(summary_visible(table_bottom(475, false)) >= 2);
    }

    #[test]
    fn scrolling_past_the_inline_header_keeps_step_metrics_labeled() {
        let step = Row::default();
        let round = RoundGroup {
            session_id: "test",
            round: 1,
            rows: vec![&step],
            totals: Totals::default(),
        };
        let rows = [Line::StepHeader, Line::Step(&step), Line::Round(&round)];
        assert_eq!(visible_header(&rows, true), ROUND_HEADER);
        assert_eq!(visible_header(&rows[1..2], true), STEP_HEADER);
        assert_eq!(
            visible_header(&rows[1..], true),
            ["步骤 / 轮次", "速度/步数", "首字/耗时"]
        );
        assert_eq!(visible_header(&rows[2..], true), ROUND_HEADER);
    }
}
