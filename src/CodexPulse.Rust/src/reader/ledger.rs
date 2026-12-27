use crate::catalog::Meta;
use crate::model::{Row, Session};
use chrono::DateTime;
use serde_json::Value;
use std::collections::{HashMap, HashSet};
use std::fs::File;
use std::io::{self, Read, Seek, SeekFrom};
use std::path::PathBuf;
use std::time::SystemTime;

const CHUNK: usize = 64 * 1024;
const MAX_LINE: usize = 16 * 1024 * 1024;
const ANCHOR: usize = 256;

#[derive(Default)]
struct Cursor {
    created: Option<SystemTime>,
    offset: u64,
    head: Vec<u8>,
    tail: Vec<u8>,
    partial: Vec<u8>,
    skipping: bool,
    ordinal: u64,
    own_start: u64,
}

pub(super) struct Ledger {
    path: PathBuf,
    initial_session: Session,
    indexed: bool,
    cursor: Cursor,
    active_turn: Option<String>,
    window_at: Option<i64>,
    active_profile: Profile,
    context: ContextReading,
    profiles: HashMap<String, Profile>,
    responses: HashSet<String>,
    rounds: HashMap<String, usize>,
    next_round: usize,
    modern: bool,
    legacy_total: u64,
    latest_decode_end: u64,
    pub(super) session: Session,
    pub(super) rows: Vec<Row>,
    pub(super) response_ids: Vec<Option<String>>,
    pub(super) checked: bool,
    pub(super) unavailable: bool,
    pub(super) was_loading: bool,
}

type TurnOrder = (i64, u64);

#[derive(Default)]
struct ContextReading {
    orders: HashMap<String, TurnOrder>,
    latest_turn: Option<TurnOrder>,
    latest_reading: Option<(Option<TurnOrder>, i64)>,
}

impl ContextReading {
    fn observe(&mut self, turn: &str, ms: i64, ordinal: u64) -> Option<TurnOrder> {
        if turn.is_empty() {
            return self.latest_turn;
        }
        let order = Some(*self.orders.entry(turn.to_owned()).or_insert((ms, ordinal)));
        self.latest_turn = self.latest_turn.max(order);
        order
    }

    fn accepts(&mut self, turn: &str, ms: i64, ordinal: u64) -> bool {
        let order = self.observe(turn, ms, ordinal);
        let reading = Some((order, ms));
        if order < self.latest_turn || reading < self.latest_reading {
            return false;
        }
        self.latest_reading = reading;
        true
    }
}

#[derive(Clone, Default)]
struct Profile {
    model: String,
    effort: String,
}

pub(super) struct Scan {
    pub(super) bytes: usize,
    pub(super) backlog: bool,
    pub(super) changed: bool,
}

impl Ledger {
    fn new(path: PathBuf, session: Session, indexed: bool) -> Self {
        Self {
            path,
            initial_session: session.clone(),
            indexed,
            cursor: Cursor::default(),
            active_turn: None,
            window_at: None,
            active_profile: Profile::default(),
            context: ContextReading::default(),
            profiles: HashMap::new(),
            responses: HashSet::new(),
            rounds: HashMap::new(),
            next_round: 0,
            modern: false,
            legacy_total: 0,
            latest_decode_end: 0,
            session,
            rows: Vec::new(),
            response_ids: Vec::new(),
            checked: false,
            unavailable: false,
            was_loading: false,
        }
    }

    pub(super) fn file(path: PathBuf) -> Self {
        let title = path
            .file_stem()
            .map(|name| name.to_string_lossy().into_owned())
            .unwrap_or_else(|| "本机会话".to_owned());
        let session = Session {
            id: title.clone(),
            title,
            ..Session::default()
        };
        Self::new(path, session, false)
    }

    pub(super) fn catalog(meta: &Meta) -> Self {
        Self::new(PathBuf::from(&meta.file), session_from_meta(meta), true)
    }

    pub(super) fn update_meta(&mut self, meta: &Meta) -> bool {
        let next = session_from_meta(meta);
        let path = PathBuf::from(&meta.file);
        if self.path != path {
            *self = Self::new(path, next, true);
            return true;
        }
        if self.initial_session == next {
            return false;
        }
        self.session.title.clone_from(&next.title);
        self.session.project.clone_from(&next.project);
        self.session.parent.clone_from(&next.parent);
        self.session.status.clone_from(&next.status);
        self.initial_session = next;
        true
    }

    pub(super) fn reset(&mut self) {
        *self = Self::new(
            self.path.clone(),
            self.initial_session.clone(),
            self.indexed,
        );
    }

    pub(super) fn metadata_only(&self) -> Session {
        self.initial_session.clone()
    }

    pub(super) fn poll(&mut self, budget: usize) -> io::Result<Scan> {
        let mut file = File::open(&self.path)?;
        let meta = file.metadata()?;
        let len = meta.len();
        let created = meta.created().ok();
        let mut changed = false;
        if self.cursor.offset != 0
            && (len < self.cursor.offset
                || self.cursor.created != created
                || !matches_at(&mut file, 0, &self.cursor.head)?
                || !matches_at(
                    &mut file,
                    self.cursor.offset - self.cursor.tail.len() as u64,
                    &self.cursor.tail,
                )?)
        {
            self.reset();
            changed = true;
        }
        self.cursor.created = created;
        if len <= self.cursor.offset {
            return Ok(Scan {
                bytes: 0,
                backlog: false,
                changed,
            });
        }
        file.seek(SeekFrom::Start(self.cursor.offset))?;
        let mut buffer = [0; CHUNK];
        let mut bytes = 0;
        while bytes < budget {
            let take = buffer.len().min(budget - bytes);
            let count = file.read(&mut buffer[..take])?;
            if count == 0 {
                break;
            }
            let chunk = &buffer[..count];
            for part in chunk.split_inclusive(|byte| *byte == b'\n') {
                changed |= self.read_part(part);
            }
            let head_left = ANCHOR - self.cursor.head.len();
            self.cursor
                .head
                .extend_from_slice(&chunk[..count.min(head_left)]);
            update_tail(&mut self.cursor.tail, chunk);
            self.cursor.offset += count as u64;
            bytes += count;
        }
        Ok(Scan {
            bytes,
            backlog: self.cursor.offset < len,
            changed,
        })
    }

    fn read_part(&mut self, part: &[u8]) -> bool {
        let terminated = part.last() == Some(&b'\n');
        let body = if terminated {
            &part[..part.len() - 1]
        } else {
            part
        };
        if self.cursor.ordinal >= self.cursor.own_start && !self.cursor.skipping {
            if self.cursor.partial.len() + body.len() > MAX_LINE {
                self.cursor.partial.clear();
                self.cursor.skipping = true;
            } else if terminated && self.cursor.partial.is_empty() {
                let changed = self.consume(body);
                self.cursor.ordinal += 1;
                return changed;
            } else {
                self.cursor.partial.extend_from_slice(body);
                if likely_body(&self.cursor.partial) {
                    self.cursor.partial.clear();
                    self.cursor.skipping = true;
                }
            }
        }
        if !terminated {
            return false;
        }
        let mut line = std::mem::take(&mut self.cursor.partial);
        let changed = !self.cursor.skipping
            && self.cursor.ordinal >= self.cursor.own_start
            && self.consume(&line);
        line.clear();
        if line.capacity() <= CHUNK {
            self.cursor.partial = line;
        }
        self.cursor.skipping = false;
        self.cursor.ordinal += 1;
        changed
    }

    fn consume(&mut self, line: &[u8]) -> bool {
        let line = line.strip_prefix(b"\xef\xbb\xbf").unwrap_or(line);
        if likely_body(line) {
            return false;
        }
        let Ok(record) = serde_json::from_slice::<Value>(line) else {
            return false;
        };
        let kind = string(&record, "type");
        let p = &record["payload"];
        if kind == "session_meta" {
            return self.meta(p);
        }
        let Some(at) = DateTime::parse_from_rfc3339(string(&record, "timestamp")).ok() else {
            return false;
        };
        let ms = at.timestamp_millis();
        match kind {
            "turn_context" if self.owns(p) => {
                let turn = string(p, "turn_id");
                self.context.observe(turn, ms, self.cursor.ordinal);
                let profile = Profile {
                    model: string(p, "model").to_owned(),
                    effort: effort(p),
                };
                if !turn.is_empty() {
                    self.profiles.insert(turn.to_owned(), profile.clone());
                }
                if turn.is_empty() || self.active_turn.as_deref() == Some(turn) {
                    self.active_profile = profile;
                }
                false
            }
            "token_usage_record" if self.owns(p) => self.modern_record(p, ms),
            "event_msg" if self.owns(p) => self.event(p, ms),
            _ => false,
        }
    }

    fn meta(&mut self, p: &Value) -> bool {
        let id = string(p, "id");
        if self.cursor.ordinal != 0 || id.is_empty() || self.indexed && id != self.session.id {
            return false;
        }
        self.cursor.own_start = number(p, "subagent_history_start_ordinal").unwrap_or(0);
        if self.indexed {
            return false;
        }
        self.session.id = id.to_owned();
        let title = string(p, "title");
        if !title.is_empty() {
            self.session.title = title.replace(['\r', '\n'], " ");
        }
        self.session.project = string(p, "cwd")
            .trim_end_matches(['/', '\\'])
            .rsplit(['/', '\\'])
            .next()
            .unwrap_or_default()
            .to_owned();
        self.session.parent = [
            string(p, "parent_thread_id"),
            string(&p["source"]["subagent"]["thread_spawn"], "parent_thread_id"),
        ]
        .into_iter()
        .find(|parent| !parent.is_empty())
        .map(str::to_owned);
        true
    }

    fn owns(&self, p: &Value) -> bool {
        let owner = string(p, "thread_id");
        owner.is_empty() || owner == self.session.id
    }

    fn modern_record(&mut self, p: &Value, ms: i64) -> bool {
        let first_modern = !self.modern;
        self.modern = true;
        let response = string(p, "response_id");
        // 同一毫秒可以写入多步。缺 ID 时保留各行，不能把时间戳当响应 ID。
        if !response.is_empty() && !self.responses.insert(response.to_owned()) {
            return false;
        }
        let turn = string(p, "turn_id");
        let model = string(p, "model");
        let context = self.profiles.get(turn).cloned().unwrap_or_default();
        let mut effort = effort(p);
        if effort.is_empty()
            && (model.is_empty() || context.model.is_empty() || model == context.model)
        {
            effort = context.effort;
        }
        let inferred = model.is_empty() && !context.model.is_empty();
        let mut row = row_usage(&p["usage"], ms, &self.session.id);
        row.model = if inferred {
            context.model
        } else {
            model.to_owned()
        };
        row.model_inferred = inferred;
        row.effort = effort;
        let id = (!response.is_empty()).then(|| response.to_owned());
        self.update_context(turn, ms, &p["usage"]);
        self.mark_updated(ms);

        // 有些过渡日志先写旧版计数。只有累计用量和详细分项均可核对时才替换该步骤。
        if first_modern
            && self.legacy_total > 0
            && number(&p["thread_token_usage"], "total_tokens") == Some(self.legacy_total)
            && row.input.is_some()
            && row.output.is_some()
            && self.rows.last().is_some_and(|old| {
                self.rounds.get(turn) == Some(&old.round)
                    && old.tokens() == row.tokens()
                    && old.input == row.input
                    && old.cached == row.cached
                    && old.output == row.output
                    && old.reasoning == row.reasoning
            })
        {
            let old = self.rows.last_mut().expect("已核对最后一个旧步骤");
            row.step = old.step;
            row.round = old.round;
            *old = row;
            *self
                .response_ids
                .last_mut()
                .expect("步骤与响应按同一顺序登记") = id;
        } else {
            self.append(turn, row, id);
        }
        true
    }

    fn event(&mut self, p: &Value, ms: i64) -> bool {
        let turn = string(p, "turn_id");
        let current = turn.is_empty()
            || self.active_turn.as_deref() == Some(turn)
            || self.active_turn.is_none()
                && self.context.orders.get(turn).copied() == self.context.latest_turn;
        let changed = match string(p, "type") {
            "task_started" => {
                let order = self.context.observe(turn, ms, self.cursor.ordinal);
                if order < self.context.latest_turn {
                    return self.mark_updated(ms);
                }
                self.active_turn = Some(turn.to_owned());
                self.active_profile = self.profiles.get(turn).cloned().unwrap_or_default();
                self.update_window(p, ms)
            }
            "task_complete" if self.active_turn.as_deref() == Some(turn) => {
                self.active_turn = None;
                let first = number(p, "time_to_first_token_ms");
                let changed = self.session.turn_first_ms != first;
                self.session.turn_first_ms = first;
                changed
            }
            "turn_aborted" | "task_aborted"
                if turn.is_empty() || self.active_turn.as_deref() == Some(turn) =>
            {
                self.active_turn = None;
                false
            }
            "token_count" => {
                let info = &p["info"];
                let window = current && self.update_window(info, ms);
                self.legacy_record(info, ms, turn) || window
            }
            "item_completed" if current && string(&p["item"], "type") == "AgentMessage" => {
                self.decode(p)
            }
            _ => false,
        };
        self.mark_updated(ms) || changed
    }

    fn update_context(&mut self, turn: &str, ms: i64, usage: &Value) {
        // 晚到的记录仍进明细。上下文只由最近一轮中时间最新的用量更新。
        if self.context.accepts(turn, ms, self.cursor.ordinal) {
            self.session.context_tokens = context_tokens(usage);
        }
    }

    fn update_window(&mut self, p: &Value, ms: i64) -> bool {
        let value = &p["model_context_window"];
        if !value.is_u64() || self.window_at.is_some_and(|at| at > ms) {
            return false;
        }
        self.window_at = Some(ms);
        let window = value.as_u64().filter(|window| *window > 0);
        let changed = self.session.context_window != window;
        self.session.context_window = window;
        changed
    }

    fn decode(&mut self, p: &Value) -> bool {
        let count =
            number(p, "content_token_count").or_else(|| number(&p["item"], "content_token_count"));
        let start = number(p, "started_at_ms").unwrap_or(0);
        let end = number(p, "completed_at_ms").unwrap_or(0);
        let elapsed = end.saturating_sub(start);
        if let Some(count) = count.filter(|count| {
            *count >= 16 && start > 0 && elapsed >= 200 && end >= self.latest_decode_end
        }) {
            self.latest_decode_end = end;
            self.session.message_tps = Some(count as f64 * 1000.0 / elapsed as f64);
            return true;
        }
        false
    }

    fn legacy_record(&mut self, info: &Value, ms: i64, turn: &str) -> bool {
        let total = context_tokens(&info["total_token_usage"]).unwrap_or(0);
        let usage = &info["last_token_usage"];
        if self.modern || total <= self.legacy_total || !usage.is_object() {
            return false;
        }
        self.legacy_total = total;
        let mut row = row_usage(usage, ms, &self.session.id);
        let turn = if turn.is_empty() {
            self.active_turn.clone().unwrap_or_default()
        } else {
            turn.to_owned()
        };
        let profile = if turn.is_empty() || self.active_turn.as_ref() == Some(&turn) {
            Some(&self.active_profile)
        } else {
            self.profiles.get(&turn)
        };
        if let Some(profile) = profile {
            row.model.clone_from(&profile.model);
            row.effort.clone_from(&profile.effort);
        }
        self.update_context(&turn, ms, usage);
        self.append(&turn, row, None);
        true
    }

    fn append(&mut self, turn: &str, mut row: Row, response_id: Option<String>) {
        row.step = self.rows.len() + 1;
        row.round = if !turn.is_empty() {
            *self.rounds.entry(turn.to_owned()).or_insert_with(|| {
                self.next_round += 1;
                self.next_round
            })
        } else {
            self.next_round += 1;
            self.next_round
        };
        self.rows.push(row);
        self.response_ids.push(response_id);
    }

    fn mark_updated(&mut self, ms: i64) -> bool {
        let changed = ms > self.session.updated_ms;
        self.session.updated_ms = self.session.updated_ms.max(ms);
        changed
    }
}

fn matches_at(file: &mut File, at: u64, expected: &[u8]) -> io::Result<bool> {
    let mut buffer = [0; ANCHOR];
    file.seek(SeekFrom::Start(at))?;
    match file.read_exact(&mut buffer[..expected.len()]) {
        Ok(()) => Ok(&buffer[..expected.len()] == expected),
        Err(err) if err.kind() == io::ErrorKind::UnexpectedEof => Ok(false),
        Err(err) => Err(err),
    }
}

fn update_tail(tail: &mut Vec<u8>, chunk: &[u8]) {
    if chunk.len() >= ANCHOR {
        tail.clear();
        tail.extend_from_slice(&chunk[chunk.len() - ANCHOR..]);
    } else {
        let discard = (tail.len() + chunk.len()).saturating_sub(ANCHOR);
        tail.drain(..discard);
        tail.extend_from_slice(chunk);
    }
}

fn likely_body(line: &[u8]) -> bool {
    let head = &line[..line.len().min(100)];
    [
        b"\"type\":\"response_item\"".as_slice(),
        b"\"type\":\"world_state\"",
    ]
    .iter()
    .any(|pattern| {
        head.windows(pattern.len())
            .any(|candidate| &candidate == pattern)
    })
}

fn session_from_meta(meta: &Meta) -> Session {
    Session {
        id: meta.id.clone(),
        title: meta.name.clone(),
        project: meta.project.clone(),
        parent: (!meta.parent.is_empty()).then(|| meta.parent.clone()),
        status: meta.status.clone(),
        ..Session::default()
    }
}

fn string<'a>(value: &'a Value, key: &str) -> &'a str {
    value[key].as_str().unwrap_or_default()
}

fn number(value: &Value, key: &str) -> Option<u64> {
    value[key].as_u64()
}

fn effort(p: &Value) -> String {
    string(p, "effort").trim().to_ascii_lowercase()
}

fn context_tokens(usage: &Value) -> Option<u64> {
    number(usage, "total_tokens")
        .or_else(|| number(usage, "input_tokens")?.checked_add(number(usage, "output_tokens")?))
}

fn row_usage(usage: &Value, ms: i64, session: &str) -> Row {
    let input = number(usage, "input_tokens");
    let output = number(usage, "output_tokens");
    Row {
        session_id: session.to_owned(),
        timestamp_ms: ms,
        input,
        output,
        recorded_total: number(usage, "total_tokens"),
        cached: number(usage, "cached_input_tokens")
            .filter(|cached| input.is_some_and(|input| *cached <= input)),
        reasoning: number(usage, "reasoning_output_tokens")
            .filter(|reasoning| output.is_some_and(|output| *reasoning <= output)),
        ..Row::default()
    }
}
