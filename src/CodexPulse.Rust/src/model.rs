use std::cell::{Ref, RefCell};
use std::collections::{BTreeMap, BTreeSet};

pub const PAGE_SIZE: usize = 30;

#[derive(Clone, Debug, Default, PartialEq)]
pub struct Session {
    pub id: String,
    pub parent: Option<String>,
    pub title: String,
    pub project: String,
    pub status: String,
    pub updated_ms: i64,
    pub context_window: Option<u64>,
    pub context_tokens: Option<u64>,
    pub message_tps: Option<f64>,
    pub turn_first_ms: Option<u64>,
}

#[derive(Clone, Debug, Default, PartialEq)]
pub struct Row {
    pub session_id: String,
    pub step: usize,
    pub round: usize,
    pub timestamp_ms: i64,
    pub model: String,
    pub effort: String,
    pub model_inferred: bool,
    pub input: Option<u64>,
    pub cached: Option<u64>,
    pub output: Option<u64>,
    pub recorded_total: Option<u64>,
    pub reasoning: Option<u64>,
    pub duration_ms: Option<u64>,
    pub first_ms: Option<u64>,
}

#[derive(Clone, Debug, Default, PartialEq)]
pub struct Snapshot {
    pub sessions: Vec<Session>,
    pub rows: Vec<Row>,
    pub active_session: Option<String>,
    pub notice: String,
}

#[derive(Clone, Debug, Default, PartialEq, Eq, PartialOrd, Ord)]
pub struct RowKey {
    pub session_id: String,
    pub step: usize,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Tab {
    Overview,
    Calls,
    Usage,
    Sessions,
    Settings,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ViewMode {
    Steps,
    Rounds,
    Summary,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Facet {
    Source,
    Model,
    Effort,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum Action {
    Tab(Tab),
    Mode(ViewMode),
    UsageDays(u32),
    UsageGroup(Facet),
    Page(i32),
    Latest,
    ToggleFlagged,
    ToggleDark,
    SelectSession(Option<String>),
    ToggleFacet(Facet),
    Filter(Facet, Option<String>),
    SelectRow(RowKey),
    SelectRound(String, usize),
    CloseDetail,
    CloseMenu,
    Scroll(i32),
}

#[derive(Clone, Debug)]
pub struct Hit {
    pub rect: [i32; 4],
    pub action: Action,
}

#[derive(Clone, Debug)]
pub struct UiState {
    pub tab: Tab,
    pub mode: ViewMode,
    pub usage_days: u32,
    pub usage_group: Facet,
    pub dark: bool,
    pub page: usize,
    pub scroll: i32,
    pub flagged: bool,
    pub session: Option<String>,
    pub source: Option<String>,
    pub model: Option<String>,
    pub effort: Option<String>,
    pub open_facet: Option<Facet>,
    pub facet_scroll: i32,
    pub selected: Option<RowKey>,
    pub selected_round: Option<(String, usize)>,
    pub anchor: Option<RowKey>,
    pub round_anchor: Option<(String, usize)>,
    pub pending: usize,
    pub cache: RefCell<Option<DerivedCache>>,
}

// 缓存只保存索引，快照发布或筛选变化时重新生成，不持有旧快照的引用。
#[derive(Clone, Debug, PartialEq, Eq)]
struct CacheKey {
    data_id: usize,
    rows_id: usize,
    row_count: usize,
    active: Option<String>,
    session: Option<String>,
    source: Option<String>,
    model: Option<String>,
    effort: Option<String>,
    flagged: bool,
}

#[derive(Clone, Debug)]
struct CachedRound {
    rows: Vec<usize>,
    totals: Totals,
}

#[derive(Clone, Debug)]
pub struct DerivedCache {
    key: CacheKey,
    rows: Vec<usize>,
    rounds: Vec<CachedRound>,
    totals: Totals,
}

#[derive(Clone, Debug, Default, PartialEq)]
pub struct Totals {
    pub count: usize,
    tokens: u64,
    tokens_known: usize,
    pub input: u64,
    pub cached: u64,
    pub output: u64,
    pub reasoning: u64,
    pub input_known: usize,
    pub cache_known: usize,
    pub output_known: usize,
    pub reasoning_known: usize,
    pub usd: f64,
    pub priced: usize,
    cost_units: u128,
}

#[derive(Clone, Debug)]
pub struct RoundGroup<'a> {
    pub session_id: &'a str,
    pub round: usize,
    pub rows: Vec<&'a Row>,
    pub totals: Totals,
}

impl Default for UiState {
    fn default() -> Self {
        Self {
            tab: Tab::Calls,
            mode: ViewMode::Steps,
            usage_days: 7,
            usage_group: Facet::Model,
            dark: false,
            page: 0,
            scroll: 0,
            flagged: false,
            session: None,
            source: None,
            model: None,
            effort: None,
            open_facet: None,
            facet_scroll: 0,
            selected: None,
            selected_round: None,
            anchor: None,
            round_anchor: None,
            pending: 0,
            cache: RefCell::new(None),
        }
    }
}

impl Hit {
    pub fn contains(&self, x: i32, y: i32) -> bool {
        x >= self.rect[0] && x < self.rect[2] && y >= self.rect[1] && y < self.rect[3]
    }
}

impl Row {
    pub fn tokens(&self) -> Option<u64> {
        self.recorded_total
            .or_else(|| self.input?.checked_add(self.output?))
    }

    pub fn key(&self) -> RowKey {
        RowKey {
            session_id: self.session_id.clone(),
            step: self.step,
        }
    }

    pub fn cache_pct(&self) -> Option<f64> {
        let (input, cached) = (self.input?, self.cached?);
        (input != 0 && cached <= input).then(|| cached as f64 * 100.0 / input as f64)
    }

    pub fn body(&self) -> Option<u64> {
        self.output?.checked_sub(self.reasoning?)
    }

    pub fn speed(&self) -> Option<f64> {
        let output = self.body()?;
        let elapsed = self.duration_ms?.checked_sub(self.first_ms?)?;
        (output > 0 && elapsed > 0).then(|| output as f64 * 1000.0 / elapsed as f64)
    }

    fn cost_units(&self) -> Option<u128> {
        if self.model_inferred {
            return None;
        }
        // 单位为 1e-10 美元。按实际单步上下文档位估算。
        let (fresh, cache, output) = match self.model.to_ascii_lowercase().as_str() {
            "gpt-6.3-astra" | "gpt-6.2-astra" => (80_000, 4_000, 400_000),
            "gpt-6.2-sol" | "gpt-6.1-sol" => (20_000, 1_000, 100_000),
            "gpt-6.1-terra" => (10_000, 500, 50_000),
            "gpt-6-astra" => (100_000, 10_000, 500_000),
            "gpt-6-sol" => (20_000, 2_000, 100_000),
            "gpt-6-luna" => (1_000, 100, 5_000),
            "gpt-5.6-sol" | "gpt-5.5" => (50_000, 5_000, 300_000),
            "gpt-5.6-terra" => (20_000, 2_000, 120_000),
            "gpt-5.6-luna" => (2_000, 200, 12_000),
            "gpt-5.4" => (25_000, 2_500, 150_000),
            _ => return None,
        };
        let input = self.input? as u128;
        let cached = self.cached? as u128;
        let output_tokens = self.output? as u128;
        let input_cost = input.checked_sub(cached)? * fresh + cached * cache;
        let output_cost = output_tokens * output;
        Some(if input > 272_000 {
            input_cost * 2 + output_cost * 3 / 2
        } else {
            input_cost + output_cost
        })
    }

    pub fn cost(&self) -> Option<f64> {
        Some(self.cost_units()? as f64 / 10_000_000_000.0)
    }

    pub fn flagged(&self) -> bool {
        self.cache_pct().is_some_and(|rate| rate < 60.0)
            || self
                .cost_units()
                .is_some_and(|value| value >= 3_000_000_000)
            || self.first_ms.is_some_and(|first| first > 8000)
    }
}

impl Totals {
    pub fn add(&mut self, row: &Row) {
        self.count += 1;
        if let Some(sum) = row.tokens().and_then(|n| self.tokens.checked_add(n)) {
            self.tokens = sum;
            self.tokens_known += 1;
        }
        if let Some(input) = row.input {
            self.input = self.input.saturating_add(input);
            self.input_known += 1;
        }
        if let (Some(input), Some(cached)) = (row.input, row.cached) {
            if cached <= input {
                self.cached = self.cached.saturating_add(cached);
                self.cache_known += 1;
            }
        }
        if let Some(output) = row.output {
            self.output = self.output.saturating_add(output);
            self.output_known += 1;
        }
        if let (Some(output), Some(reasoning)) = (row.output, row.reasoning) {
            if reasoning <= output {
                self.reasoning = self.reasoning.saturating_add(reasoning);
                self.reasoning_known += 1;
            }
        }
        if let Some(cost) = row.cost_units() {
            self.cost_units += cost;
            self.priced += 1;
            self.usd = self.cost_units as f64 / 10_000_000_000.0;
        }
    }

    pub fn from_rows<'a>(rows: impl IntoIterator<Item = &'a Row>) -> Self {
        let mut total = Self::default();
        for row in rows {
            total.add(row);
        }
        total
    }

    pub fn cache_pct(&self) -> Option<f64> {
        (self.input > 0 && self.input_known == self.count && self.cache_known == self.count)
            .then(|| self.cached as f64 * 100.0 / self.input as f64)
    }

    pub fn body(&self) -> Option<u64> {
        (self.count > 0 && self.output_known == self.count && self.reasoning_known == self.count)
            .then(|| self.output.saturating_sub(self.reasoning))
    }

    pub fn cost(&self) -> Option<f64> {
        (self.priced > 0).then_some(self.usd)
    }

    pub fn tokens(&self) -> Option<u64> {
        (self.count > 0 && self.tokens_known == self.count).then_some(self.tokens)
    }

    pub fn missing(&self) -> usize {
        self.count - self.priced
    }
}

impl Snapshot {
    pub fn row(&self, key: &RowKey) -> Option<&Row> {
        self.rows
            .iter()
            .find(|row| row.step == key.step && row.session_id == key.session_id)
    }

    pub fn session(&self, id: &str) -> Option<&Session> {
        self.sessions.iter().find(|session| session.id == id)
    }

    fn family(&self, root: &str) -> BTreeSet<&str> {
        let mut children = BTreeMap::<&str, Vec<&str>>::new();
        for session in &self.sessions {
            if let Some(parent) = &session.parent {
                children.entry(parent).or_default().push(&session.id);
            }
        }
        let mut family = BTreeSet::new();
        if let Some(session) = self.session(root) {
            let mut queue = vec![session.id.as_str()];
            while let Some(id) = queue.pop() {
                if family.insert(id) {
                    if let Some(ids) = children.get(id) {
                        queue.extend(ids.iter().copied());
                    }
                }
            }
        } else {
            // 单文件读取时元数据可能晚于使用记录。
            if let Some(row) = self.rows.iter().find(|row| row.session_id == root) {
                family.insert(row.session_id.as_str());
            }
        }
        family
    }

    pub fn source_label(&self, id: &str) -> String {
        let mut root = id;
        let mut seen = BTreeSet::new();
        while let Some(parent) = self.session(root).and_then(|s| s.parent.as_deref()) {
            if !seen.insert(root) {
                break;
            }
            root = parent;
        }
        if root == id {
            "主会话".to_owned()
        } else {
            let family = self.family(root);
            let index = family
                .into_iter()
                .filter(|candidate| *candidate != root)
                .position(|candidate| candidate == id);
            index.map_or_else(|| "子会话".to_owned(), |i| format!("子{}", i + 1))
        }
    }

    fn scope_indices(&self, ui: &UiState) -> Vec<usize> {
        let Some(root) = ui.session.as_deref().or(self.active_session.as_deref()) else {
            return Vec::new();
        };
        let family = self.family(root);
        let mut indices: Vec<_> = self
            .rows
            .iter()
            .enumerate()
            .filter(|(_, row)| family.contains(row.session_id.as_str()))
            .map(|(index, _)| index)
            .collect();
        indices.sort_unstable_by(|a, b| {
            let (a, b) = (&self.rows[*a], &self.rows[*b]);
            b.timestamp_ms
                .cmp(&a.timestamp_ms)
                .then(a.session_id.cmp(&b.session_id))
                .then(b.step.cmp(&a.step))
        });
        indices
    }

    pub fn scope(&self, ui: &UiState) -> Vec<&Row> {
        self.scope_indices(ui)
            .into_iter()
            .map(|index| &self.rows[index])
            .collect()
    }

    fn facet_value(row: &Row, facet: Facet) -> &str {
        match facet {
            Facet::Source => &row.session_id,
            Facet::Model => &row.model,
            Facet::Effort => &row.effort,
        }
    }

    fn matches(row: &Row, ui: &UiState, except: Option<Facet>) -> bool {
        (!ui.flagged || row.flagged())
            && [
                (Facet::Source, &ui.source),
                (Facet::Model, &ui.model),
                (Facet::Effort, &ui.effort),
            ]
            .iter()
            .all(|(facet, key)| {
                except == Some(*facet)
                    || key
                        .as_deref()
                        .is_none_or(|value| value == Self::facet_value(row, *facet))
            })
    }

    fn derived<'a>(&self, ui: &'a UiState) -> Ref<'a, DerivedCache> {
        let key = CacheKey {
            data_id: self as *const Self as usize,
            rows_id: self.rows.as_ptr() as usize,
            row_count: self.rows.len(),
            active: self.active_session.clone(),
            session: ui.session.clone(),
            source: ui.source.clone(),
            model: ui.model.clone(),
            effort: ui.effort.clone(),
            flagged: ui.flagged,
        };
        if ui
            .cache
            .borrow()
            .as_ref()
            .is_none_or(|cache| cache.key != key)
        {
            let rows: Vec<_> = self
                .scope_indices(ui)
                .into_iter()
                .filter(|index| Self::matches(&self.rows[*index], ui, None))
                .collect();
            let mut positions = BTreeMap::new();
            let mut rounds: Vec<CachedRound> = Vec::new();
            let mut totals = Totals::default();
            for index in &rows {
                let row = &self.rows[*index];
                let key = (row.session_id.as_str(), row.round);
                let group = *positions.entry(key).or_insert_with(|| {
                    rounds.push(CachedRound {
                        rows: Vec::new(),
                        totals: Totals::default(),
                    });
                    rounds.len() - 1
                });
                rounds[group].rows.push(*index);
                rounds[group].totals.add(row);
                totals.add(row);
            }
            ui.cache.replace(Some(DerivedCache {
                key,
                rows,
                rounds,
                totals,
            }));
        }
        Ref::map(ui.cache.borrow(), |cache| {
            cache.as_ref().expect("derived cache")
        })
    }

    pub fn filtered(&self, ui: &UiState) -> Vec<&Row> {
        self.derived(ui)
            .rows
            .iter()
            .map(|index| &self.rows[*index])
            .collect()
    }

    pub fn filtered_count(&self, ui: &UiState) -> usize {
        self.derived(ui).rows.len()
    }

    pub fn page_rows(&self, ui: &UiState) -> Vec<&Row> {
        self.derived(ui)
            .rows
            .iter()
            .skip(ui.page_start())
            .take(PAGE_SIZE)
            .map(|index| &self.rows[*index])
            .collect()
    }

    fn round_group<'a>(&'a self, cached: &CachedRound) -> RoundGroup<'a> {
        let first = &self.rows[cached.rows[0]];
        RoundGroup {
            session_id: &first.session_id,
            round: first.round,
            rows: cached.rows.iter().map(|index| &self.rows[*index]).collect(),
            totals: cached.totals.clone(),
        }
    }

    pub fn round_count(&self, ui: &UiState) -> usize {
        self.derived(ui).rounds.len()
    }

    pub fn page_rounds(&self, ui: &UiState) -> Vec<RoundGroup<'_>> {
        self.derived(ui)
            .rounds
            .iter()
            .skip(ui.page_start())
            .take(PAGE_SIZE)
            .map(|round| self.round_group(round))
            .collect()
    }

    pub fn totals(&self, ui: &UiState) -> Totals {
        self.derived(ui).totals.clone()
    }

    pub fn facets(&self, ui: &UiState, facet: Facet) -> Vec<(String, usize)> {
        let mut counts = BTreeMap::<String, usize>::new();
        for row in self.scope(ui) {
            let count = counts
                .entry(Self::facet_value(row, facet).to_owned())
                .or_default();
            if Self::matches(row, ui, Some(facet)) {
                *count += 1;
            }
        }
        let selected = match facet {
            Facet::Source => &ui.source,
            Facet::Model => &ui.model,
            Facet::Effort => &ui.effort,
        };
        if let Some(key) = selected {
            counts.entry(key.clone()).or_default();
        }
        counts.into_iter().collect()
    }

    pub fn demo() -> Self {
        let now = chrono::Local::now().timestamp_millis();
        let titles = [
            "优化搜索结果的键盘导航",
            "检查焦点顺序",
            "验证窄屏布局",
            "简化文档站的目录结构",
            "补齐搜索测试",
            "整理无障碍检查清单",
            "调整文章页的行距",
            "优化索引加载速度",
            "校对入门指南",
            "设计图标网格",
            "更新组件示例",
        ];
        let waits = [
            2160, 1284, 3471, 836, 1965, 2703, 9023, 1532, 2890, 1032, 1678,
        ];
        let rates = [
            72.0, 79.2, 64.7, 59.4, 68.2, 56.3, 62.5, 70.1, 54.2, 65.7, 61.3, 48.1, 57.6, 63.9,
        ];
        let curve = [
            37, 39, 51, 46, 61, 62, 55, 64, 68, 73, 50, 39, 42, 54, 68, 71, 62, 65, 58, 39, 45, 48,
            72, 82, 74, 68, 78, 81, 69, 64, 67, 72,
        ];
        let mut sessions = Vec::new();
        let mut rows = Vec::new();
        for n in 0..175 {
            let id = format!("demo-{n}");
            let end = now - n as i64 * 37_000;
            let count = match n {
                0 => 711,
                1..=10 => 20,
                11..=31 => 19,
                _ => 52,
            };
            sessions.push(Session {
                id: id.clone(),
                parent: (1..=31).contains(&n).then(|| "demo-0".to_owned()),
                title: format!("{} {n}", titles[n % titles.len()]),
                project: if n < 5 { "docs" } else { "reader" }.to_owned(),
                status: "completed".to_owned(),
                updated_ms: end,
                context_window: Some(258_400),
                context_tokens: None,
                message_tps: Some(curve[curve.len() - 1 - (n * 5 % curve.len())] as f64),
                turn_first_ms: Some(waits[((count - 1) % 4 + n * 5) % waits.len()]),
            });
            for i in 0..count {
                let j = count - 1 - i;
                let k = j + n * 5;
                let model = if n == 2 || matches!(k % 15, 4 | 5 | 9) {
                    "gpt-6.2-sol"
                } else {
                    "gpt-6.3-astra"
                };
                let effort = if n == 1 {
                    "high"
                } else if model == "gpt-6.2-sol" {
                    "medium"
                } else if matches!(k % 11, 3 | 6 | 8) {
                    "xhigh"
                } else {
                    "high"
                };
                let input = (20560 + i * 185 + n * 117) as u64;
                let cached = match k % 13 {
                    2 => 0,
                    7 => input * 47 / 100,
                    _ => input - 317 - (k * 233 % 4780) as u64,
                };
                let reasoning = ((k * 137 + 126) % 530) as u64;
                let body = if k == 0 {
                    648
                } else {
                    ((k * 213 + 48) % 715 + 20) as u64
                };
                let first = waits[k % waits.len()];
                let elapsed = first
                    + (body as f64 * 1000.0 / rates[k % rates.len()]).round_ties_even() as u64;
                if j == 0 {
                    sessions.last_mut().unwrap().context_tokens = Some(input + body + reasoning);
                }
                rows.push(Row {
                    session_id: id.clone(),
                    step: i + 1,
                    round: i / 4 + 1,
                    timestamp_ms: end - 24_000 * j as i64,
                    model: model.to_owned(),
                    effort: effort.to_owned(),
                    model_inferred: false,
                    input: Some(input),
                    cached: Some(cached),
                    output: Some(body + reasoning),
                    recorded_total: None,
                    reasoning: Some(reasoning),
                    duration_ms: Some(elapsed),
                    first_ms: Some(first),
                });
            }
        }
        Self {
            sessions,
            rows,
            active_session: Some("demo-0".to_owned()),
            notice: "离线演示".to_owned(),
        }
    }
}

#[derive(PartialEq)]
enum ReadingLine<'a> {
    Step(&'a str, usize),
    Round(&'a str, usize),
    StepHeader,
}

impl UiState {
    pub fn page_start(&self) -> usize {
        self.pending + self.page.saturating_mul(PAGE_SIZE)
    }

    pub fn pages(&self, data: &Snapshot) -> usize {
        let len = match self.mode {
            ViewMode::Steps => data.filtered_count(self),
            ViewMode::Rounds => data.round_count(self),
            ViewMode::Summary => return 1,
        };
        len.saturating_sub(self.pending).div_ceil(PAGE_SIZE).max(1)
    }

    fn reset(&mut self) {
        self.page = 0;
        self.scroll = 0;
        self.anchor = None;
        self.round_anchor = None;
        self.pending = 0;
        self.selected = None;
        self.selected_round = None;
        self.open_facet = None;
        self.facet_scroll = 0;
    }

    pub fn replace_snapshot(&mut self, current: &mut Snapshot, next: Snapshot) {
        // 整页锚点只处理顶部追加。晚到记录和展开轮次内新增的步骤也会挤动阅读行。
        let track = self.tab == Tab::Calls
            && self.scroll > 0
            && current.active_session == next.active_session;
        let cache = track.then(|| current.derived(self));
        let old = std::mem::replace(current, next);
        let line = cache.and_then(|cache| self.page_lines(&old, &cache).nth(self.scroll as usize));
        self.refresh(current);
        if let Some(line) = line {
            let index = self
                .page_lines(current, &current.derived(self))
                .position(|row| row == line);
            if let Some(index) = index {
                self.scroll = index as i32;
            }
        }
    }

    // 与调用明细的显示顺序一致。只遍历当前页，复用快照已有的排序与分组索引。
    fn page_lines<'a, 'd: 'a>(
        &'a self,
        data: &'d Snapshot,
        cache: &'a DerivedCache,
    ) -> impl Iterator<Item = ReadingLine<'d>> + 'a {
        let step = |&i: &usize| {
            let row = &data.rows[i];
            ReadingLine::Step(&row.session_id, row.step)
        };
        let (rows, rounds): (&[usize], &[CachedRound]) = match self.mode {
            ViewMode::Steps => (&cache.rows, &[]),
            ViewMode::Rounds => (&[], &cache.rounds),
            ViewMode::Summary => (&[], &[]),
        };
        let steps = rows
            .iter()
            .skip(self.page_start())
            .take(PAGE_SIZE)
            .map(step);
        let groups = rounds.iter().skip(self.page_start()).take(PAGE_SIZE);
        steps.chain(groups.flat_map(move |group| {
            let row = &data.rows[group.rows[0]];
            let expanded = self
                .selected_round
                .as_ref()
                .is_some_and(|(id, round)| *id == row.session_id && *round == row.round);
            let children: &[usize] = if expanded { &group.rows } else { &[] };
            std::iter::once(ReadingLine::Round(&row.session_id, row.round))
                .chain(expanded.then_some(ReadingLine::StepHeader))
                .chain(children.iter().map(step))
        }))
    }

    pub fn refresh(&mut self, data: &Snapshot) {
        let previous = self.cache.replace(None);
        let root_changed = previous.is_some_and(|cache| cache.key.active != data.active_session);
        if self.session.is_none() && root_changed {
            self.source = None;
            self.reset();
        }
        self.update_anchor(data);
    }

    fn update_anchor(&mut self, data: &Snapshot) {
        let hold = self.pending > 0
            || self.page > 0
            || self.scroll > 0
            || self.selected.is_some()
            || self.selected_round.is_some();
        let (len, pending, step_anchor, round_anchor) = {
            let derived = data.derived(self);
            match self.mode {
                ViewMode::Steps => {
                    let pending = self
                        .anchor
                        .as_ref()
                        .filter(|_| hold)
                        .and_then(|anchor| {
                            derived.rows.iter().position(|index| {
                                let row = &data.rows[*index];
                                row.step == anchor.step && row.session_id == anchor.session_id
                            })
                        })
                        .unwrap_or(0);
                    let anchor = derived
                        .rows
                        .get(pending)
                        .map(|index| data.rows[*index].key());
                    (derived.rows.len(), pending, anchor, None)
                }
                ViewMode::Rounds => {
                    let first = |round: &CachedRound| &data.rows[round.rows[0]];
                    let pending = self
                        .round_anchor
                        .as_ref()
                        .filter(|_| hold)
                        .and_then(|(id, round)| {
                            derived.rounds.iter().position(|group| {
                                let row = first(group);
                                row.session_id == *id && row.round == *round
                            })
                        })
                        .unwrap_or(0);
                    let anchor = derived
                        .rounds
                        .get(pending)
                        .map(first)
                        .map(|row| (row.session_id.clone(), row.round));
                    (derived.rounds.len(), pending, None, anchor)
                }
                ViewMode::Summary => (0, 0, None, None),
            }
        };
        self.pending = pending;
        self.anchor = step_anchor;
        self.round_anchor = round_anchor;
        let pages = len.saturating_sub(self.pending).div_ceil(PAGE_SIZE).max(1);
        self.page = self.page.min(pages - 1);
        if self
            .selected
            .as_ref()
            .is_some_and(|key| data.row(key).is_none())
        {
            self.selected = None;
        }
    }

    pub fn apply(&mut self, action: Action, data: &Snapshot) {
        let reset_anchor = matches!(
            action,
            Action::Mode(_)
                | Action::Latest
                | Action::ToggleFlagged
                | Action::SelectSession(_)
                | Action::Filter(_, _)
        ) || (self.anchor.is_none() && self.round_anchor.is_none());
        match action {
            Action::Tab(tab) => {
                self.tab = tab;
                self.open_facet = None;
                self.scroll = 0;
            }
            Action::Mode(mode) => {
                self.mode = mode;
                self.reset();
            }
            Action::UsageDays(days) => {
                if matches!(days, 1 | 7 | 14 | 30) {
                    self.usage_days = days;
                    self.scroll = 0;
                }
            }
            Action::UsageGroup(group) => {
                self.usage_group = group;
                self.scroll = 0;
            }
            Action::Page(delta) => {
                self.page = self
                    .page
                    .saturating_add_signed(delta as isize)
                    .min(self.pages(data) - 1);
                self.scroll = 0;
                self.selected = None;
                self.selected_round = None;
                self.open_facet = None;
            }
            Action::Latest => self.reset(),
            Action::ToggleFlagged => {
                self.flagged = !self.flagged;
                self.reset();
            }
            Action::ToggleDark => self.dark = !self.dark,
            Action::SelectSession(session) => {
                self.session = session;
                self.source = None;
                self.reset();
                self.tab = Tab::Calls;
            }
            Action::ToggleFacet(facet) => {
                self.facet_scroll = 0;
                self.open_facet = if self.open_facet == Some(facet) {
                    None
                } else {
                    Some(facet)
                }
            }
            Action::Filter(facet, value) => {
                match facet {
                    Facet::Source => self.source = value,
                    Facet::Model => self.model = value,
                    Facet::Effort => self.effort = value,
                }
                self.reset();
            }
            Action::SelectRow(key) => {
                self.selected = if self.selected.as_ref() == Some(&key) {
                    None
                } else {
                    Some(key)
                }
            }
            Action::SelectRound(source, round) => {
                let key = (source, round);
                self.selected_round = if self.selected_round.as_ref() == Some(&key) {
                    None
                } else {
                    Some(key)
                };
                self.selected = None;
            }
            Action::CloseDetail => {
                if self.selected.take().is_none() {
                    self.selected_round = None;
                }
            }
            Action::CloseMenu => {
                self.open_facet = None;
                self.facet_scroll = 0;
            }
            Action::Scroll(delta) if self.open_facet.is_some() => {
                self.facet_scroll = self.facet_scroll.saturating_add(delta).max(0);
            }
            Action::Scroll(delta) => self.scroll = self.scroll.saturating_add(delta).max(0),
        }
        if reset_anchor {
            self.update_anchor(data);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn usage_controls_preserve_call_navigation_and_limit_supported_days() {
        let data = Snapshot::demo();
        let mut ui = UiState::default();
        ui.refresh(&data);
        ui.apply(
            Action::Filter(Facet::Model, Some("gpt-6.3-astra".to_owned())),
            &data,
        );
        ui.apply(Action::Page(2), &data);
        let anchor = ui.anchor.clone();
        ui.apply(Action::Tab(Tab::Usage), &data);
        assert_eq!((ui.usage_days, ui.usage_group), (7, Facet::Model));
        ui.apply(Action::UsageDays(14), &data);
        ui.apply(Action::UsageDays(2), &data);
        ui.apply(Action::UsageGroup(Facet::Source), &data);
        ui.apply(Action::Tab(Tab::Calls), &data);
        assert_eq!((ui.usage_days, ui.usage_group), (14, Facet::Source));
        assert_eq!(ui.page, 2);
        assert_eq!(ui.anchor, anchor);
        assert_eq!(ui.model.as_deref(), Some("gpt-6.3-astra"));
    }

    #[test]
    fn demo_matches_wpf_baseline_and_scopes_calls_to_the_active_family() {
        let mut data = Snapshot::demo();
        let mut ui = UiState::default();
        ui.refresh(&data);
        assert_eq!(data.sessions.len(), 175);
        assert_eq!(data.rows.len(), 8746);
        assert_eq!(data.filtered_count(&ui), 1310);
        assert_eq!(data.round_count(&ui), 333);
        assert_eq!(ui.pages(&data), 44);
        let total = data.totals(&ui);
        assert_eq!(
            (total.input, total.cached, total.output, total.reasoning),
            (75_753_403, 63_767_422, 839_380, 347_297)
        );
        assert_eq!(total.cost(), Some(131.9022758));
        let history = Totals::from_rows(&data.rows);
        assert_eq!(history.input + history.output, 358_937_303);
        assert_eq!(history.tokens(), Some(358_937_303));
        assert_eq!(total.tokens(), Some(75_753_403 + 839_380));
        assert_eq!(history.cost(), Some(708.8333585));
        ui.apply(Action::Page(i32::MAX), &data);
        assert_eq!(ui.page, 43);
        assert_eq!(data.page_rows(&ui).len(), 20);
        ui.apply(Action::SelectRow(data.page_rows(&ui)[0].key()), &data);
        data.active_session = None;
        ui.refresh(&data);
        assert_eq!(data.filtered_count(&ui), 0);
        assert_eq!(data.totals(&ui).cost(), None);
        assert_eq!(ui.page, 0);
        assert_eq!(ui.selected, None);
    }

    #[test]
    fn prices_and_context_threshold_use_known_step_values() {
        let mut row = Row {
            model: "gpt-6.3-astra".to_owned(),
            input: Some(272_000),
            cached: Some(272_000),
            output: Some(0),
            reasoning: Some(0),
            duration_ms: Some(1000),
            first_ms: Some(0),
            ..Default::default()
        };
        assert_eq!(row.cost(), Some(0.1088));
        assert_eq!(row.cache_pct(), Some(100.));
        assert_eq!(row.speed(), None);
        assert!(!row.flagged());
        row.input = Some(272_001);
        assert_eq!(row.cost(), Some(0.217616));
        row.model_inferred = true;
        assert_eq!(row.cost(), None);
        row.model_inferred = false;
        row.input = Some(37_500);
        row.cached = Some(0);
        assert_eq!(row.cost(), Some(0.30));
        assert_eq!(row.cost_units(), Some(3_000_000_000));
        row.cached = None;
        assert_eq!(row.cost(), None);
        assert_eq!(row.cache_pct(), None);
        assert!(!row.flagged());
        row.first_ms = Some(8001);
        assert!(row.flagged());
    }

    #[test]
    fn scrolled_steps_hold_the_visible_row_when_late_data_arrives() {
        let mut data = Snapshot::demo();
        let mut ui = UiState::default();
        ui.refresh(&data);
        ui.apply(Action::Page(1), &data);
        ui.apply(Action::Scroll(6), &data);
        let rows = data.page_rows(&ui);
        let before = rows[6].key();
        let mut late = rows[2].clone();
        late.step += 10_000;
        let mut next = data.clone();
        next.rows.push(late);
        ui.replace_snapshot(&mut data, next);
        assert_eq!(before, data.page_rows(&ui)[ui.scroll as usize].key());
        assert_eq!((ui.page, ui.pending, data.totals(&ui).count), (1, 0, 1311));
    }

    #[test]
    fn scrolled_round_keeps_the_expanded_step_and_selection() {
        let mut data = Snapshot::demo();
        let mut ui = UiState::default();
        ui.apply(Action::Mode(ViewMode::Rounds), &data);
        let first = &data.page_rounds(&ui)[0];
        ui.apply(
            Action::SelectRound(first.session_id.into(), first.round),
            &data,
        );
        // 第 0 行是轮次，第 1 行是列标题，之后才是逐步数据。
        ui.apply(Action::Scroll(2), &data);
        let before = first.rows[0].key();
        ui.apply(Action::SelectRow(before.clone()), &data);
        let mut added = first.rows[0].clone();
        added.step += 1;
        added.timestamp_ms += 1000;
        let mut next = data.clone();
        next.rows.push(added);
        ui.replace_snapshot(&mut data, next);
        let expanded = &data.page_rounds(&ui)[0];
        assert_eq!(before, expanded.rows[ui.scroll as usize - 2].key());
        assert_eq!(ui.selected, Some(before));
        assert_eq!(data.totals(&ui).count, 1311);
    }

    #[test]
    fn cached_pages_keep_a_stable_anchor_and_totals_include_new_rows() {
        let mut data = Snapshot::demo();
        let mut ui = UiState::default();
        ui.refresh(&data);
        ui.apply(Action::Page(2), &data);
        let before = data.page_rows(&ui)[0].key();
        let mut added = data.page_rows(&UiState::default())[0].clone();
        added.step += 1;
        added.round += 1;
        added.timestamp_ms += 1000;
        data.rows.push(added.clone());
        ui.refresh(&data);
        assert_eq!(ui.pending, 1);
        assert_eq!(before, data.page_rows(&ui)[0].key());
        assert_eq!(data.totals(&ui).count, 1311);
        ui.apply(Action::Latest, &data);
        assert_eq!(ui.pending, 0);
        assert_eq!(data.page_rows(&ui)[0].key(), added.key());
        ui.apply(Action::Mode(ViewMode::Rounds), &data);
        assert_eq!(data.round_count(&ui), 334);
        let mut by_source = UiState::default();
        by_source.apply(
            Action::Filter(Facet::Source, Some("demo-1".to_owned())),
            &data,
        );
        assert_eq!(data.filtered_count(&by_source), 20);
        assert_eq!(data.totals(&by_source).count, 20);
        assert_eq!(data.round_count(&by_source), 5);
    }

    #[test]
    fn round_anchor_survives_a_new_round_without_dropping_it_from_totals() {
        let mut data = Snapshot::demo();
        let mut ui = UiState::default();
        ui.apply(Action::Mode(ViewMode::Rounds), &data);
        ui.apply(Action::Page(2), &data);
        let first = &data.page_rounds(&ui)[0];
        let before = (first.session_id.to_owned(), first.round);
        let mut added = data.page_rows(&UiState::default())[0].clone();
        added.step += 1;
        added.round += 1;
        added.timestamp_ms += 1000;
        data.rows.push(added);
        ui.refresh(&data);
        let first = &data.page_rounds(&ui)[0];
        assert_eq!((first.session_id.to_owned(), first.round), before);
        assert_eq!(ui.pending, 1);
        assert_eq!(data.round_count(&ui), 334);
        assert_eq!(data.totals(&ui).count, 1311);
    }

    #[test]
    fn filter_options_keep_unknown_separate_from_unrestricted() {
        let data = Snapshot {
            active_session: Some("test".to_owned()),
            rows: vec![
                Row {
                    session_id: "test".to_owned(),
                    step: 1,
                    ..Default::default()
                },
                Row {
                    session_id: "test".to_owned(),
                    step: 2,
                    model: "gpt-6.3-astra".to_owned(),
                    ..Default::default()
                },
            ],
            ..Default::default()
        };
        let mut ui = UiState::default();
        assert_eq!(data.filtered_count(&ui), 2);
        ui.apply(Action::Filter(Facet::Model, Some(String::new())), &data);
        assert_eq!(data.filtered_count(&ui), 1);
        assert_eq!(data.page_rows(&ui)[0].step, 1);
        assert_eq!(
            data.facets(&ui, Facet::Model),
            vec![(String::new(), 1), ("gpt-6.3-astra".to_owned(), 1)]
        );
        assert_eq!(data.totals(&ui).cost(), None);
    }
}
