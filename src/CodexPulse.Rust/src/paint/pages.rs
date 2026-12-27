use super::calls::{all_known, cost_total};
use super::*;
use crate::model::{Facet, Totals};
use chrono::{DateTime, Days, Local, NaiveDate};
use std::collections::BTreeMap;

const TRACE_INK: u32 = 0x61efc8;
const SESSION_ROW: i32 = 58;
const SESSION_TOP: i32 = CONTENT_TOP + 100;

impl Panel<'_> {
    pub(super) fn overview(&mut self) {
        let left = CONTENT_MARGIN;
        let right = self.width - left;
        let top = CONTENT_TOP;
        let bottom = self.height - CONTENT_BOTTOM;
        let Some(selected) = self.selected_session() else {
            self.card([left, top, right, bottom]);
            let note = self.data.notice.clone();
            self.empty([left, top, right, bottom], "暂无可查看的会话", &note);
            return;
        };
        let speed = selected.message_tps;
        let first = selected.turn_first_ms;
        let context = selected.context_tokens;
        let capacity = selected.context_window;
        let mut rows: Vec<_> = self
            .data
            .rows
            .iter()
            .filter(|r| r.session_id == selected.id)
            .collect();
        rows.sort_unstable_by_key(|row| (row.timestamp_ms, row.step));
        let total = Totals::from_rows(rows.iter().copied());
        let recent: Vec<_> = rows[rows.len().saturating_sub(32)..]
            .iter()
            .map(|row| row.speed())
            .collect();

        let room = bottom - top;
        let speed_end = top + (room * 36 / 100).clamp(128, 240);
        let context_top = speed_end + 10;
        let context_end = context_top + (room / 5).clamp(78, 112);
        let x = left + 20;
        let end = right - 20;
        let split = x + ((end - x) / 3).clamp(193, 270);
        // 以同一块深色背景衬托真实采样波形，两种主题共用读数对比度。
        let hero = Palette::new(true);
        let (start, finish) = if self.ui.dark {
            (0x112f36, 0x142436)
        } else {
            (0x10383e, 0x182d46)
        };
        self.c
            .wash([left, top, right, speed_end], 14, start, finish);
        let head = top + ((speed_end - top) / 9).clamp(13, 25);
        self.c.text(
            [x, head, split, head + 22],
            "上段输出速度",
            14,
            hero.secondary,
            true,
            LEFT,
        );
        let value = speed.map_or_else(|| "—".into(), |v| format!("{v:.1}"));
        let unit = if speed.is_some() { "tok/s" } else { "" };
        let max_size = ((speed_end - top) * 31 / 100).clamp(39, 58);
        let size = (24..=max_size)
            .rev()
            .find(|s| self.c.text_width(&value, *s, true) < split - x - 50)
            .unwrap_or(24);
        let width = self.c.text_width(&value, size, true);
        let mid = (top + speed_end) / 2 - 1;
        self.c.text(
            [x, mid - size / 2 - 6, split - 45, mid + size / 2 + 6],
            &value,
            size,
            if speed.is_some() {
                hero.accent
            } else {
                hero.subtle
            },
            true,
            LEFT,
        );
        let baseline = mid + size / 3;
        self.c.text(
            [x + width + 6, baseline - 16, split, baseline + 5],
            unit,
            14,
            hero.secondary,
            true,
            LEFT,
        );
        let foot = speed_end - (head - top);
        self.c.text(
            [x, foot - 22, x + 65, foot],
            "上轮首字",
            13,
            hero.secondary,
            false,
            LEFT,
        );
        self.c.text(
            [x + 65, foot - 22, split - 7, foot],
            &seconds(first),
            16,
            hero.text,
            true,
            LEFT,
        );
        self.c.fill([split, head, split + 1, foot], 0x34515a);
        let chart = split + 21;
        self.c.text(
            [chart, head, end - 155, head + 22],
            &if recent.is_empty() {
                "逐步速度".into()
            } else {
                format!("最近 {} 步速度", recent.len())
            },
            14,
            hero.text,
            true,
            LEFT,
        );
        if let Some(last) = recent.iter().rev().flatten().next() {
            self.c.text(
                [end - 155, head, end, head + 22],
                &format!("最近实测  {last:.1} tok/s"),
                12,
                hero.secondary,
                false,
                RIGHT,
            );
            self.speed_trace([chart, head + 34, end, foot - 5], &recent);
        } else {
            self.c.text(
                [chart, head + 26, end, foot],
                "暂无可匹配的单步计时",
                13,
                hero.subtle,
                false,
                CENTER,
            );
        }

        self.card([left, context_top, right, context_end]);
        let ratio = context
            .zip(capacity.filter(|v| *v > 0))
            .map(|(used, max)| used as f64 / max as f64);
        let remain = context
            .zip(capacity)
            .map(|(used, max)| max.saturating_sub(used));
        let middle = (context_top + context_end) / 2;
        let gap = (context_end - context_top) / 4;
        self.c.text(
            [x, middle - gap - 13, end - 120, middle - gap + 11],
            "上下文窗口",
            15,
            self.p.text,
            true,
            LEFT,
        );
        self.c.text(
            [end - 120, middle - gap - 14, end, middle - gap + 10],
            &percent(ratio.map(|v| v * 100.0)),
            18,
            self.p.accent,
            true,
            RIGHT,
        );
        let rail = [x, middle - 3, end, middle + 4];
        self.c.round(rail, 4, self.p.rail, self.p.rail);
        if let Some(ratio) = ratio {
            let fill = ((end - x) as f64 * ratio.clamp(0.0, 1.0)).round() as i32;
            if fill > 0 {
                self.c.round(
                    [x, rail[1], x + fill, rail[3]],
                    4,
                    self.p.accent,
                    self.p.accent,
                );
            }
        }
        self.c.text(
            [x, middle + gap - 9, end - 190, middle + gap + 11],
            &format!("已用  {}  /  {} Token", known(context), known(capacity)),
            13,
            self.p.secondary,
            false,
            LEFT,
        );
        self.c.text(
            [end - 190, middle + gap - 9, end, middle + gap + 11],
            &format!("剩余  {}", known(remain)),
            13,
            self.p.secondary,
            false,
            RIGHT,
        );

        let totals_y = context_end + 10;
        let rounds = rows
            .iter()
            .map(|row| row.round)
            .collect::<std::collections::BTreeSet<_>>()
            .len();
        let height = bottom - totals_y;
        if height < 88 {
            return;
        }
        self.card([left, totals_y, right, bottom]);
        let title_y = totals_y + (height / 8).clamp(18, 32);
        self.c.text(
            [x, title_y - 13, end - 240, title_y + 13],
            "会话累计",
            15,
            self.p.text,
            true,
            LEFT,
        );
        self.c.text(
            [end - 240, title_y - 13, end, title_y + 13],
            &format!(
                "{} 轮对话   ·   {} 次调用",
                exact(Some(rounds as u64)),
                exact(Some(total.count as u64))
            ),
            13,
            self.p.secondary,
            false,
            RIGHT,
        );
        self.key_metrics([x, title_y + 13, end, totals_y + height * 2 / 3], &total);
        if height >= 128 {
            let input = all_known(total.input, total.input_known, total.count);
            let cached = all_known(total.cached, total.cache_known, total.count);
            let fresh = input.zip(cached).map(|(a, b)| a.saturating_sub(b));
            self.token_parts(
                [x, totals_y + height * 2 / 3, end, bottom],
                &[
                    ("新输入", fresh, self.p.amber),
                    ("缓存读取", cached, self.p.blue),
                    (
                        "思考",
                        all_known(total.reasoning, total.reasoning_known, total.count),
                        self.p.purple,
                    ),
                    ("正文", total.body(), self.p.green),
                ],
            );
        }
    }

    // 上段输出与逐步计时来源不同，折线只串联连续且有实测值的步骤。
    fn speed_trace(&mut self, bounds: [i32; 4], values: &[Option<f64>]) {
        let [left, top, right, bottom] = bounds;
        let peak = values.iter().flatten().copied().fold(0., f64::max);
        let x = left + 39;
        let w = right - x - 6;
        for i in 0..=2 {
            let y = top + (bottom - top) * i / 2;
            self.c.fill([x, y, right, y + 1], 0x304856);
            if i != 1 {
                let label = if i == 0 && peak > 0. {
                    short(peak, 1, "")
                } else if i == 2 {
                    "0".into()
                } else {
                    String::new()
                };
                self.c.text(
                    [left - 6, y - 10, x - 6, y + 10],
                    &label,
                    11,
                    0xa6bfcd,
                    false,
                    RIGHT,
                );
            }
        }
        let mut segment = Vec::new();
        let mut last = None;
        for (i, value) in values.iter().enumerate() {
            if let Some(v) = value {
                let dx = if values.len() > 1 {
                    w * i as i32 / (values.len() as i32 - 1)
                } else {
                    w / 2
                };
                let dy = if peak > 0. {
                    (f64::from(bottom - top) * v / peak).round() as i32
                } else {
                    0
                };
                last = Some((x + dx, bottom - dy));
                segment.push((x + dx, bottom - dy));
            } else {
                self.trace_segment(&segment, bottom);
                segment.clear();
            }
        }
        self.trace_segment(&segment, bottom);
        if let Some((x, y)) = last {
            self.c.dot(x - 5, y - 5, 11, 0x28585d);
            self.c.dot(x - 3, y - 3, 7, TRACE_INK);
        }
    }
    fn trace_segment(&self, points: &[(i32, i32)], base: i32) {
        if let [(x, y)] = points {
            self.c.dot(x - 2, y - 2, 5, TRACE_INK);
        } else if points.len() > 1 {
            self.c.area(points, base, TRACE_INK);
            self.c.line(points, TRACE_INK, 2);
        }
    }

    fn key_metrics(&mut self, bounds: [i32; 4], totals: &Totals) {
        let [left, y, right, bottom] = bounds;
        let mid = (y + bottom) / 2;
        let size = ((bottom - y) * 2 / 5).clamp(19, 29);
        let span = (right - left) / 3;
        for (i, (label, value, ink)) in [
            ("总 Token", known(total_tokens(totals)), self.p.text),
            ("预估费用", cost_total(totals), self.p.accent),
            ("缓存命中率", percent(totals.cache_pct()), self.p.text),
        ]
        .into_iter()
        .enumerate()
        {
            let x = left + i as i32 * span;
            if i > 0 {
                self.c.fill(
                    [x - 17, mid - size + 3, x - 16, mid + size - 2],
                    self.p.line,
                );
            }
            self.c.text(
                [x, mid - size / 2 - 13, x + span - 22, mid - size / 2 + 5],
                label,
                13,
                self.p.secondary,
                false,
                LEFT,
            );
            self.c.text(
                [x, mid - size / 2 + 4, x + span - 22, mid + size / 2 + 12],
                &value,
                size,
                ink,
                true,
                LEFT,
            );
        }
    }
    fn token_parts(&mut self, bounds: [i32; 4], entries: &[(&str, Option<u64>, u32)]) {
        let [x, top, end, bottom] = bounds;
        let span = (end - x) / entries.len() as i32;
        let height = bottom - top;
        let rail = top + height / 6;
        let mid = top + height * 3 / 5;
        let amount: Option<u64> = entries
            .iter()
            .map(|(_, n, _)| *n)
            .try_fold(0_u64, |sum, n| sum.checked_add(n?));
        let mut sum = 0;
        let mut left = x;
        for (i, (label, n, color)) in entries.iter().enumerate() {
            let at = x + i as i32 * span;
            self.c.dot(at, mid - 3, 6, *color);
            self.c.text(
                [at + 11, mid - 11, at + span - 4, mid + 11],
                &format!("{label}  {}", known(*n)),
                13,
                self.p.secondary,
                false,
                LEFT,
            );
            if let Some(amount) = amount.filter(|n| *n > 0) {
                sum += n.unwrap_or_default();
                let right = x + ((end - x) as f64 * sum as f64 / amount as f64).round() as i32;
                if right > left {
                    self.c.fill([left, rail, right, rail + 6], *color);
                    left = right;
                }
            }
        }
    }
    pub(super) fn usage(&mut self) {
        let left = CONTENT_MARGIN;
        let right = self.width - left;
        let top = CONTENT_TOP;
        let bottom = self.height - CONTENT_BOTTOM;
        let x = left + 16;
        let end = right - 16;
        let days = self.ui.usage_days;
        let (first_day, end_day, dated_rows) = usage_source(self.data, days);
        let mut daily = BTreeMap::<NaiveDate, Totals>::new();
        let mut totals = Totals::default();
        let mut by = BTreeMap::<&str, Totals>::new();
        let mut sessions = std::collections::BTreeSet::new();
        for (day, row) in dated_rows {
            daily.entry(day).or_default().add(row);
            totals.add(row);
            sessions.insert(&row.session_id);
            let key = usage_group_key(row, self.ui.usage_group);
            by.entry(key).or_default().add(row);
        }
        let chart_end = usage_chart_end(bottom);
        self.card([left, top, right, chart_end]);
        let date = if days == 1 {
            end_day.format("%m/%d").to_string()
        } else {
            format!(
                "{} – {}",
                first_day.format("%m/%d"),
                end_day.format("%m/%d")
            )
        };
        self.c.text(
            [x, top + 8, end - 256, top + 45],
            &format!("{date}   本地 {} 个会话", sessions.len()),
            13,
            self.p.text,
            true,
            LEFT,
        );
        self.c.round(
            [end - 252, top + 11, end, top + 40],
            8,
            self.p.rail,
            self.p.rail,
        );
        for (i, (count, label)) in [
            (1, "今天"),
            (7, "近 7 天"),
            (14, "近 14 天"),
            (30, "近 30 天"),
        ]
        .into_iter()
        .enumerate()
        {
            let at = end - 252 + i as i32 * 63;
            self.button(
                [at + 2, top + 13, at + 61, top + 38],
                label,
                days == count,
                Action::UsageDays(count),
            );
        }
        let input = all_known(totals.input, totals.input_known, totals.count);
        let output = all_known(totals.output, totals.output_known, totals.count);
        let cached = all_known(totals.cached, totals.cache_known, totals.count);

        let fresh = input.zip(cached).map(|(a, b)| a.saturating_sub(b));
        self.key_metrics([x, top + 44, end, top + 104], &totals);
        self.token_parts(
            [x, top + 104, end, top + 150],
            &[
                ("新输入", fresh, self.p.amber),
                ("缓存读取", cached, self.p.blue),
                ("输出用量", output, self.p.green),
            ],
        );
        let chart_top = top + 150;
        self.c.fill([x, chart_top, end, chart_top + 1], self.p.line);
        self.c.text(
            [x, chart_top + 4, end - 270, chart_top + 34],
            "每日用量",
            14,
            self.p.text,
            true,
            LEFT,
        );
        if totals.count == 0 {
            self.empty(
                [x, chart_top + 40, end, chart_end],
                "所选日期没有用量记录",
                "",
            );
        } else {
            let values: Vec<_> = (0..days)
                .map(|i| {
                    let date = first_day
                        .checked_add_days(Days::new(u64::from(i)))
                        .unwrap_or(end_day);
                    // 空日期没有记录；已有记录但缺失用量时保留未知。
                    (date, daily.get(&date).map_or(Some(0), total_tokens))
                })
                .collect();
            self.daily_bars([x, chart_top, end, chart_end], &values);
        }
        let rank_top = chart_end + 10;
        if rank_top + 48 > bottom {
            return;
        }
        self.card([left, rank_top, right, bottom]);
        self.c.text(
            [x, rank_top + 8, x + 77, rank_top + 38],
            "用量排行",
            14,
            self.p.text,
            true,
            LEFT,
        );
        self.c.round(
            [x + 78, rank_top + 8, x + 263, rank_top + 38],
            8,
            self.p.rail,
            self.p.rail,
        );
        for (i, (group, label)) in [
            (Facet::Model, "模型"),
            (Facet::Effort, "档位"),
            (Facet::Source, "会话"),
        ]
        .into_iter()
        .enumerate()
        {
            let at = x + 80 + i as i32 * 61;
            self.button(
                [at, rank_top + 10, at + 59, rank_top + 36],
                label,
                self.ui.usage_group == group,
                Action::UsageGroup(group),
            );
        }
        for (label, at) in [("Token", end - 173), ("调用", end - 98), ("预估费用", end)] {
            self.c.text(
                [at - 75, rank_top + 8, at, rank_top + 38],
                label,
                12,
                self.p.secondary,
                false,
                RIGHT,
            );
        }
        let mut ordered: Vec<_> = by.into_iter().collect();
        ordered.sort_by(|(ka, a), (kb, b)| {
            b.input
                .saturating_add(b.output)
                .cmp(&a.input.saturating_add(a.output))
                .then(ka.cmp(kb))
        });
        let peak = ordered
            .iter()
            .filter_map(|(_, t)| total_tokens(t))
            .max()
            .unwrap_or(0);
        let row_top = rank_top + 46;
        let max = usage_visible(bottom);
        let scroll = (self.ui.scroll.max(0) as usize).min(ordered.len().saturating_sub(max));
        for (i, (key, t)) in ordered.iter().skip(scroll).take(max).enumerate() {
            let y = row_top + i as i32 * 32;
            let count = total_tokens(t);
            let label = match self.ui.usage_group {
                Facet::Model => model_name(key),
                Facet::Effort => effort_name(key),
                Facet::Source => self
                    .data
                    .session(key)
                    .filter(|s| !s.title.is_empty())
                    .map_or(*key, |s| s.title.as_str()),
            };

            self.c.text(
                [x, y, x + 26, y + 32],
                &(scroll + i + 1).to_string(),
                12,
                self.p.subtle,
                false,
                LEFT,
            );
            let bar = end - 372;
            self.c.text(
                [x + 27, y, bar - 10, y + 32],
                label,
                13,
                self.p.text,
                true,
                LEFT,
            );
            if let Some(amount) = count.filter(|_| peak > 0) {
                self.c.round(
                    [bar, y + 14, bar + 105, y + 19],
                    3,
                    self.p.rail,
                    self.p.rail,
                );
                let fill = (105. * amount as f64 / peak as f64).round() as i32;
                self.c.round(
                    [bar, y + 14, bar + fill, y + 19],
                    3,
                    self.p.accent,
                    self.p.accent,
                );
            }
            self.c.text(
                [end - 260, y, end - 173, y + 32],
                &known(count),
                13,
                self.p.text,
                true,
                RIGHT,
            );
            self.c.text(
                [end - 167, y, end - 98, y + 32],
                &exact(Some(t.count as u64)),
                13,
                self.p.secondary,
                false,
                RIGHT,
            );
            self.c.text(
                [end - 90, y, end, y + 32],
                &cost_total(t),
                13,
                self.p.accent,
                true,
                RIGHT,
            );
        }
        self.scroll_thumb(right - 7, row_top, bottom - 6, ordered.len(), max, scroll);
    }
    fn daily_bars(&mut self, bounds: [i32; 4], values: &[(NaiveDate, Option<u64>)]) {
        let [x, top, end, bottom] = bounds;
        let base = bottom - 26;
        let chart_top = top + 38;
        if values.is_empty() || base <= chart_top {
            return;
        }
        let days = values.len() as i32;
        let peak = values.iter().filter_map(|(_, v)| *v).max();
        let label = if values.iter().any(|(_, v)| v.is_none()) {
            "—  表示用量记录不完整".to_owned()
        } else {
            format!("单日最高  {} Token", known(peak))
        };
        self.c.text(
            [end - 260, top + 4, end, top + 34],
            &label,
            12,
            self.p.secondary,
            false,
            RIGHT,
        );
        for i in 0..=2 {
            let y = base - (base - chart_top) * i / 2;
            self.c.fill([x, y, end, y + 1], self.p.line);
        }
        let width = (((end - x) / days) * 3 / 5).clamp(4, 45);
        let labels = days.clamp(1, 7);
        for (i, (date, amount)) in values.iter().enumerate() {
            let center = x + (end - x) * (2 * i as i32 + 1) / (days * 2);
            let left = center - width / 2;
            let right = left + width;
            let color = if i + 1 == values.len() {
                self.p.accent
            } else {
                self.p.blue
            };
            if let Some(amount) = amount {
                let height = (f64::from(base - chart_top) * *amount as f64
                    / peak.unwrap_or(1).max(1) as f64)
                    .round() as i32;
                if *amount > 0 {
                    self.c.gradient(
                        [left, base - height.max(1), right, base],
                        color,
                        blend(self.p.panel, color, 0.47),
                    );
                }
            } else {
                self.c.text(
                    [left - 1, base - 22, right + 1, base],
                    "—",
                    11,
                    self.p.subtle,
                    false,
                    CENTER,
                );
            }
            if (0..labels).any(|n| n * (days - 1) / (labels - 1).max(1) == i as i32) {
                let at = (center - 24).clamp(x, end - 48);
                self.c.text(
                    [at, base + 1, at + 48, bottom - 3],
                    &date.format("%m/%d").to_string(),
                    11,
                    self.p.secondary,
                    false,
                    CENTER,
                );
            }
        }
    }
    pub(super) fn sessions(&mut self) {
        let left = CONTENT_MARGIN;
        let right = self.width - left;
        let top = CONTENT_TOP;
        let bottom = self.height - CONTENT_BOTTOM;
        let x = left + 14;
        let end = right - 14;
        self.card([left, top, right, bottom]);
        self.c.text(
            [x, top + 6, end - 112, top + 40],
            &format!("本地会话  {}", self.data.sessions.len()),
            15,
            self.p.text,
            true,
            LEFT,
        );
        self.c.text(
            [x, top + 6, end, top + 40],
            "按最近更新排序",
            13,
            self.p.secondary,
            false,
            RIGHT,
        );
        if let Some(session) = self
            .data
            .active_session
            .as_deref()
            .and_then(|id| self.data.session(id))
        {
            let bounds = [x, top + 43, end, top + 88];
            let action = Action::SelectSession(None);
            let fill = self.interactive(bounds, &action, self.p.select);
            self.c.round(bounds, 9, fill, fill);
            self.c.text(
                [x + 14, bounds[1], x + 84, bounds[3]],
                "当前会话",
                13,
                self.p.accent,
                true,
                LEFT,
            );
            let title = if session.title.is_empty() {
                &session.id
            } else {
                &session.title
            };
            self.c.text(
                [x + 86, bounds[1], end - 106, bounds[3]],
                title,
                14,
                self.p.text,
                true,
                LEFT,
            );
            self.c.text(
                [end - 96, bounds[1], end - 15, bounds[3]],
                "查看明细 ›",
                13,
                self.p.accent,
                true,
                RIGHT,
            );
            self.hit(bounds, action);
        } else {
            self.c.text(
                [x, top + 43, end, top + 88],
                "尚未定位当前会话",
                13,
                self.p.secondary,
                false,
                LEFT,
            );
        }
        let mut list: Vec<_> = self
            .data
            .sessions
            .iter()
            .filter(|s| Some(&s.id) != self.data.active_session.as_ref())
            .collect();
        list.sort_by(|a, b| b.updated_ms.cmp(&a.updated_ms).then(a.id.cmp(&b.id)));
        let max = ((bottom - SESSION_TOP - 7) / SESSION_ROW).max(0) as usize;
        let offset = (self.ui.scroll.max(0) as usize).min(list.len().saturating_sub(max));
        if list.is_empty() {
            let notice = self.data.notice.clone();
            self.empty([left, SESSION_TOP, right, bottom], "暂无其他会话", &notice);
        }
        let mut visible: BTreeMap<_, (Totals, Option<&Row>)> = list
            .iter()
            .skip(offset)
            .take(max)
            .map(|session| (session.id.as_str(), (Totals::default(), None)))
            .collect();
        for row in &self.data.rows {
            if let Some((totals, latest)) = visible.get_mut(row.session_id.as_str()) {
                totals.add(row);
                if latest.as_ref().is_none_or(|prev| {
                    (row.timestamp_ms, row.step) > (prev.timestamp_ms, prev.step)
                }) {
                    *latest = Some(row);
                }
            }
        }
        for (i, session) in list.iter().enumerate().skip(offset).take(max) {
            let y = SESSION_TOP + (i - offset) as i32 * SESSION_ROW;
            let bounds = [x, y, end, y + SESSION_ROW - 2];

            let action = Action::SelectSession(Some(session.id.clone()));
            let selected = Some(&session.id) == self.ui.session.as_ref();
            let fill = self.interactive(
                bounds,
                &action,
                if selected {
                    self.p.select
                } else {
                    self.p.panel
                },
            );
            if selected || self.heat(&action) > 0. {
                self.c.round(bounds, 8, fill, fill);
            }
            if i > offset {
                self.c.fill([x + 8, y - 2, end - 8, y - 1], self.p.line);
            }
            let color = if session.parent.is_some() {
                self.p.child_ink
            } else {
                self.p.accent
            };
            let cx = x + 21;
            let cy = y + 28;
            if session.parent.is_some() {
                self.c.line(
                    &[(cx - 5, cy - 5), (cx - 5, cy + 4), (cx + 5, cy + 4)],
                    color,
                    2,
                );
                self.c.dot(cx - 8, cy - 9, 6, color);
                self.c.dot(cx + 2, cy + 1, 6, color);
            } else {
                self.c
                    .round([cx - 9, cy - 7, cx + 9, cy + 6], 4, fill, color);
                self.c.line(
                    &[(cx - 5, cy + 5), (cx - 5, cy + 9), (cx, cy + 5)],
                    color,
                    1,
                );
            }
            let title = if session.title.is_empty() {
                session.id.as_str()
            } else {
                &session.title
            };
            let tag = if session.parent.is_some() {
                "代理"
            } else {
                "会话"
            };
            let caption = if session.project.is_empty() {
                tag.into()
            } else {
                format!("{tag}   ·   {}", session.project)
            };
            self.c.text(
                [x + 42, y + 4, end - 245, y + 29],
                title,
                14,
                self.p.text,
                true,
                LEFT,
            );
            self.c.text(
                [x + 42, y + 29, end - 245, y + 50],
                &caption,
                12,
                self.p.secondary,
                false,
                LEFT,
            );
            if let Some((totals, latest)) = visible.get(session.id.as_str()) {
                let profile = latest.map_or_else(|| "—".to_owned(), profile);
                self.c.text(
                    [end - 238, y + 4, end - 88, y + 29],
                    &profile,
                    12,
                    self.p.secondary,
                    true,
                    RIGHT,
                );
                self.c.text(
                    [end - 238, y + 29, end - 88, y + 50],
                    &format!("{} Token", known(total_tokens(totals))),
                    12,
                    self.p.subtle,
                    false,
                    RIGHT,
                );
            }
            let status = status_label(&session.status);
            let ink = match status {
                "进行中" => self.p.green,
                "失败" => self.p.red,
                "已中断" => self.p.amber,
                _ => self.p.secondary,
            };
            self.c.text(
                [end - 80, y + 4, end - 10, y + 29],
                status,
                12,
                ink,
                true,
                RIGHT,
            );
            let date = local_date(session.updated_ms)
                .map_or_else(|| "—".into(), |date| date.format("%m/%d").to_string());
            self.c.text(
                [end - 80, y + 29, end - 10, y + 50],
                &date,
                12,
                self.p.subtle,
                false,
                RIGHT,
            );
            self.hit(bounds, action);
        }
        self.scroll_thumb(right - 7, SESSION_TOP, bottom - 7, list.len(), max, offset);
    }

    pub(super) fn settings(&mut self) {
        let left = CONTENT_MARGIN;
        let right = self.width - left;
        let top = CONTENT_TOP;
        let bottom = self.height - CONTENT_BOTTOM;
        let x = left + 18;
        let end = right - 18;
        let space = bottom - top;
        let preview_end = top + (space * 43 / 100).clamp(148, 212);
        self.card([left, top, right, preview_end]);
        self.c.text(
            [x, top + 4, end, top + 43],
            "界面主题",
            15,
            self.p.text,
            true,
            LEFT,
        );
        let mid = (x + end) / 2;
        self.theme_preview([x, top + 44, mid - 6, preview_end - 16], false);
        self.theme_preview([mid + 6, top + 44, end, preview_end - 16], true);
        let notes = preview_end + 10;
        let notice = self.data.notice.as_str();
        let show = !matches!(notice, "" | "离线演示");
        let stop = (notes + if show { 297 } else { 245 }).min(bottom);
        self.card([left, notes, right, stop]);
        self.c.text(
            [x, notes + 3, end - 160, notes + 43],
            "本地记录",
            15,
            self.p.text,
            true,
            LEFT,
        );
        self.c.text(
            [end - 160, notes + 3, end, notes + 43],
            "Codex Pulse  ·  Rust",
            12,
            self.p.subtle,
            false,
            RIGHT,
        );
        let lines = [
            (
                "数据来源",
                "演示使用模拟数据。本地模式读取本机记录，也可指定会话文件。",
            ),
            (
                "逐步计时",
                "首字和速度仅显示可匹配的单步计时，缺失时显示长横线。",
            ),
            (
                "预估费用",
                "按模型与 Token 用量估算，星号表示部分调用缺少用量或价格。",
            ),
            ("记录状态", notice),
        ];
        let count = if show { 4 } else { 3 };
        let row = (stop - notes - 50) / count;
        for (i, (label, note)) in lines.iter().take(count as usize).enumerate() {
            let y = notes + 43 + i as i32 * row;
            self.c.fill([x, y, end, y + 1], self.p.line);
            self.c
                .text([x, y, x + 88, y + row], label, 13, self.p.text, true, LEFT);
            self.c.text(
                [x + 98, y, end, y + row],
                note,
                13,
                self.p.secondary,
                false,
                LEFT,
            );
        }
    }
    fn theme_preview(&mut self, bounds: [i32; 4], dark: bool) {
        let [x, y, right, bottom] = bounds;
        let selected = self.ui.dark == dark;
        let sample = Palette::new(dark);
        let line = if selected {
            self.p.accent
        } else {
            blend(self.p.line, self.p.accent, self.heat(&Action::ToggleDark))
        };
        let bg = if selected {
            sample.frame
        } else {
            self.interactive(bounds, &Action::ToggleDark, sample.frame)
        };
        self.c.round(bounds, 10, bg, line);
        let mid = (y + bottom) / 2;
        let end = x + (right - x) / 2;
        let card = [x + 15, mid - 31, end, mid + 31];
        self.c.round(card, 6, sample.panel, sample.line);
        self.c
            .fill([x + 25, mid - 20, x + 57, mid - 16], sample.text);
        self.c
            .fill([x + 25, mid - 10, end - 19, mid - 7], sample.line);
        self.c.fill([x + 25, mid - 3, end - 35, mid], sample.line);
        self.c
            .fill([x + 25, mid + 13, end - 10, mid + 18], sample.rail);
        self.c
            .fill([x + 25, mid + 13, end - 48, mid + 18], sample.accent);
        self.c.text(
            [end + 16, y, right - 38, bottom],
            if dark { "深色" } else { "浅色" },
            15,
            sample.text,
            true,
            LEFT,
        );
        let cx = right - 25;
        self.c.dot(
            cx - 8,
            mid - 8,
            16,
            if selected {
                sample.accent
            } else {
                sample.subtle
            },
        );
        if selected {
            self.c.line(
                &[(cx - 4, mid), (cx - 1, mid + 3), (cx + 4, mid - 3)],
                sample.panel,
                2,
            );
        } else {
            self.c.dot(cx - 7, mid - 7, 14, bg);
            self.hit(bounds, Action::ToggleDark);
        }
    }
}

fn total_tokens(totals: &Totals) -> Option<u64> {
    all_known(totals.input, totals.input_known, totals.count)
        .zip(all_known(totals.output, totals.output_known, totals.count))
        .map(|(input, output)| input.saturating_add(output))
}

fn local_date(ms: i64) -> Option<NaiveDate> {
    (ms > 0)
        .then(|| DateTime::from_timestamp_millis(ms))
        .flatten()
        .map(|date| date.with_timezone(&Local).date_naive())
}

fn usage_source(data: &Snapshot, days: u32) -> (NaiveDate, NaiveDate, Vec<(NaiveDate, &Row)>) {
    let mut dated: Vec<_> = data
        .rows
        .iter()
        .filter_map(|row| local_date(row.timestamp_ms).map(|day| (day, row)))
        .collect();
    let today = Local::now().date_naive();
    let last = if data.notice == "离线演示" {
        dated.iter().map(|(day, _)| *day).max().unwrap_or(today)
    } else {
        today
    };
    let first = last
        .checked_sub_days(Days::new(u64::from(days.saturating_sub(1))))
        .unwrap_or(last);
    dated.retain(|(day, _)| *day >= first && *day <= last);
    (first, last, dated)
}

fn usage_group_key(row: &Row, group: Facet) -> &str {
    match group {
        Facet::Source => &row.session_id,
        Facet::Model => &row.model,
        Facet::Effort => &row.effort,
    }
}

fn usage_chart_end(bottom: i32) -> i32 {
    let space = bottom - CONTENT_TOP;
    CONTENT_TOP + (space * 62 / 100).clamp(243, 390)
}
fn usage_visible(bottom: i32) -> usize {
    ((bottom - usage_chart_end(bottom) - 62) / 32).max(0) as usize
}

pub(super) fn clamp_scroll(height: i32, data: &Snapshot, ui: &mut UiState) {
    let bottom = height - CONTENT_BOTTOM;
    let limit = match ui.tab {
        Tab::Usage => {
            let (_, _, rows) = usage_source(data, ui.usage_days);
            let groups: std::collections::BTreeSet<_> = rows
                .into_iter()
                .map(|(_, row)| usage_group_key(row, ui.usage_group))
                .collect();
            groups.len().saturating_sub(usage_visible(bottom))
        }
        Tab::Sessions => {
            let count = data
                .sessions
                .iter()
                .filter(|s| Some(&s.id) != data.active_session.as_ref())
                .count();
            let visible = ((bottom - SESSION_TOP - 7) / SESSION_ROW).max(0) as usize;
            count.saturating_sub(visible)
        }
        _ => 0,
    };
    ui.scroll = ui.scroll.clamp(0, limit as i32);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn token_totals_require_complete_rows_but_preserve_real_zeroes() {
        let zero = Row {
            input: Some(0),
            output: Some(0),
            ..Default::default()
        };
        let partial = Row {
            input: Some(240),
            ..Default::default()
        };
        assert_eq!(total_tokens(&Totals::default()), None);
        assert_eq!(total_tokens(&Totals::from_rows([&zero])), Some(0));
        assert_eq!(total_tokens(&Totals::from_rows([&zero, &partial])), None);
    }

    #[test]
    fn compact_usage_and_session_lists_scroll_to_the_last_complete_row() {
        let data = Snapshot::demo();
        let mut ui = UiState {
            tab: Tab::Usage,
            usage_group: Facet::Source,
            scroll: i32::MAX,
            ..Default::default()
        };
        clamp_scroll(475, &data, &mut ui);
        assert_eq!(ui.scroll as usize + 2, data.sessions.len());
        ui.tab = Tab::Sessions;
        ui.scroll = i32::MAX;
        clamp_scroll(475, &data, &mut ui);
        // 四行历史记录，另有一行固定显示当前会话。
        assert_eq!(ui.scroll as usize + 4 + 1, data.sessions.len());
    }
}
