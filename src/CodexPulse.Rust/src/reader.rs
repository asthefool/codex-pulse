use crate::catalog::{self, Meta, Route};
use crate::model::Snapshot;
use std::collections::{HashMap, HashSet, VecDeque};
use std::io;
use std::path::PathBuf;
use std::time::{Duration, Instant};

mod ledger;
mod timing;
use ledger::Ledger;
use timing::TimingIndex;

const READ_PER_FILE: usize = 512 * 1024;
const READ_ACTIVE: usize = 2 * 1024 * 1024;
const READ_PER_POLL: usize = 4 * 1024 * 1024;
const CATALOG_INTERVAL: Duration = Duration::from_secs(10);

pub struct Reader {
    source: Source,
    published: bool,
    loading: bool,
}

enum Source {
    File(Box<Ledger>),
    Local(Box<Local>),
}

struct Local {
    home: PathBuf,
    local_app_data: PathBuf,
    route: Route,
    process: Option<u32>,
    catalog: Vec<Meta>,
    ledgers: HashMap<String, Ledger>,
    active: Option<String>,
    pinned: Option<String>,
    pinned_changed: bool,
    catalog_at: Option<Instant>,
    next: usize,
    notice: String,
    timing_path: Option<PathBuf>,
    timings: TimingIndex,
}

impl Reader {
    pub fn new(path: PathBuf) -> Self {
        Self {
            source: Source::File(Box::new(Ledger::file(path))),
            published: false,
            loading: false,
        }
    }

    pub fn local(home: PathBuf, local_app_data: PathBuf) -> Self {
        let timing_path = home
            .parent()
            .map(|parent| parent.join(".codex-lb").join("store.db"));
        Self {
            source: Source::Local(Box::new(Local {
                home,
                local_app_data,
                route: Route::default(),
                process: None,
                catalog: Vec::new(),
                ledgers: HashMap::new(),
                active: None,
                pinned: None,
                pinned_changed: false,
                catalog_at: None,
                next: 0,
                notice: String::new(),
                timing_path,
                timings: TimingIndex::default(),
            })),
            published: false,
            loading: false,
        }
    }

    pub fn set_process(&mut self, process: u32) {
        if let Source::Local(local) = &mut self.source {
            local.process = Some(process);
            self.published = false;
        }
    }

    pub fn set_standalone(&mut self) {
        if let Source::Local(local) = &mut self.source {
            local.process = None;
            self.published = false;
        }
    }

    pub fn set_selection(&mut self, selection: Option<String>) {
        if let Source::Local(local) = &mut self.source {
            if selection != local.pinned {
                local.pinned = selection;
                local.pinned_changed = true;
            }
        }
    }

    pub fn poll(&mut self) -> Result<Option<Snapshot>, String> {
        let result = self.read();
        if result.is_err() {
            self.published = false;
            self.loading = false;
        }
        result
    }

    pub fn loading(&self) -> bool {
        self.loading
    }

    fn read(&mut self) -> Result<Option<Snapshot>, String> {
        let snapshot = match &mut self.source {
            Source::File(ledger) => {
                let scanned = ledger
                    .poll(READ_PER_POLL)
                    .map_err(|_| "会话文件无法读取，稍后会自动重试".to_owned())?;
                if !self.published || scanned.changed || scanned.backlog != ledger.was_loading {
                    let notice = loading_notice(scanned.backlog);
                    ledger.was_loading = scanned.backlog;
                    Some(Snapshot {
                        active_session: Some(ledger.session.id.clone()),
                        sessions: vec![ledger.session.clone()],
                        rows: ledger.rows.clone(),
                        notice,
                    })
                } else {
                    None
                }
            }
            Source::Local(local) => local.poll(!self.published, &mut self.loading)?,
        };
        if let Source::File(ledger) = &self.source {
            self.loading = ledger.was_loading;
        }
        self.published |= snapshot.is_some();
        Ok(snapshot)
    }
}

impl Local {
    fn poll(&mut self, first: bool, is_loading: &mut bool) -> Result<Option<Snapshot>, String> {
        let route = self
            .route
            .read(&self.local_app_data, self.process.unwrap_or(0));
        let route_id = route.as_ref().ok().filter(|id| !id.is_empty());
        let route_changed = self.process.is_some() && route_id != self.active.as_ref();
        let mut changed = first;
        if self
            .catalog_at
            .is_none_or(|at| at.elapsed() >= CATALOG_INTERVAL)
            || route_changed && route_id.is_some_and(|id| !self.ledgers.contains_key(id))
        {
            let next = catalog::read(&self.home).map_err(|err| err.to_string())?;
            changed |= self.catalog != next;
            self.catalog = next;
            self.catalog_at = Some(Instant::now());
            let ids: HashSet<_> = self.catalog.iter().map(|meta| meta.id.as_str()).collect();
            self.ledgers.retain(|id, _| ids.contains(id.as_str()));
            for meta in &self.catalog {
                let old = self
                    .ledgers
                    .entry(meta.id.clone())
                    .or_insert_with(|| Ledger::catalog(meta));
                changed |= old.update_meta(meta);
            }
        }

        let active = if self.process.is_none() {
            self.catalog
                .iter()
                .find(|meta| !self.ledgers[&meta.id].unavailable)
                .map(|meta| meta.id.clone())
        } else {
            route_id.cloned()
        };
        changed |= active != self.active;
        self.active = active;
        changed |= std::mem::take(&mut self.pinned_changed);

        let now = Instant::now();
        let mut budget = READ_PER_POLL;
        if let Some(ledger) = self.active.as_ref().and_then(|id| self.ledgers.get_mut(id)) {
            changed |= poll_ledger(ledger, &mut budget, READ_ACTIVE);
        }
        let pinned = self
            .pinned
            .as_ref()
            .filter(|id| Some(*id) != self.active.as_ref());
        if let Some(ledger) = pinned.and_then(|id| self.ledgers.get_mut(id)) {
            changed |= poll_ledger(ledger, &mut budget, READ_PER_FILE);
        }
        let length = self.catalog.len();
        if length != 0 {
            self.next %= length;
        }
        for _ in 0..length {
            if budget == 0 || now.elapsed() >= Duration::from_millis(90) {
                break;
            }
            let meta = &self.catalog[self.next];
            self.next = (self.next + 1) % length;
            if Some(&meta.id) != self.active.as_ref() && Some(&meta.id) != pinned {
                if let Some(ledger) = self.ledgers.get_mut(&meta.id) {
                    changed |= poll_ledger(ledger, &mut budget, READ_PER_FILE);
                }
            }
        }

        let scope = timing_scope(
            self.pinned.as_deref().or(self.active.as_deref()),
            &self.catalog,
        );
        let mut ambiguous = HashSet::new();
        if let Some(path) = &self.timing_path {
            let mut seen = HashSet::new();
            for response in self
                .catalog
                .iter()
                .filter(|meta| scope.contains(meta.id.as_str()))
                .map(|meta| &self.ledgers[&meta.id])
                .filter(|ledger| !ledger.unavailable)
                .flat_map(|ledger| ledger.response_ids.iter().filter_map(Option::as_deref))
            {
                if !seen.insert(response) {
                    ambiguous.insert(response);
                }
            }
            let responses: Vec<_> = seen.into_iter().collect();
            changed |= self.timings.refresh(path, &responses);
        }
        let mut failed = 0;
        let mut loading = false;
        for ledger in self.ledgers.values() {
            failed += usize::from(ledger.unavailable);
            loading |= !ledger.unavailable && (!ledger.checked || ledger.was_loading);
        }
        *is_loading = loading;
        let notice = if route.is_err() {
            "Codex 会话定位暂不可用，稍后会自动重试".to_owned()
        } else if self.process.is_some() && self.active.is_none() {
            "等待 Codex 当前会话".to_owned()
        } else if self
            .active
            .as_ref()
            .is_some_and(|id| self.ledgers.get(id).is_none_or(|ledger| ledger.unavailable))
        {
            "当前会话的本地记录不可用，稍后会自动重试".to_owned()
        } else if loading && failed > 0 {
            format!("正在读取本机历史 • {failed} 个会话暂不可用")
        } else if failed > 0 {
            format!("{failed} 个会话暂不可用")
        } else {
            loading_notice(loading)
        };
        changed |= notice != self.notice;
        self.notice = notice;
        if !changed {
            return Ok(None);
        }

        let mut snapshot = Snapshot {
            active_session: self.active.clone(),
            notice: self.notice.clone(),
            ..Snapshot::default()
        };
        for meta in &self.catalog {
            let ledger = &self.ledgers[&meta.id];
            if ledger.unavailable {
                snapshot.sessions.push(ledger.metadata_only());
            } else {
                snapshot.sessions.push(ledger.session.clone());
                snapshot
                    .rows
                    .extend(ledger.rows.iter().cloned().zip(&ledger.response_ids).map(
                        |(mut row, response)| {
                            if scope.contains(meta.id.as_str()) {
                                if let Some((duration, first)) =
                                    response.as_deref().and_then(|id| {
                                        self.timings.matched(id, &row, ambiguous.contains(id))
                                    })
                                {
                                    row.duration_ms = Some(duration);
                                    row.first_ms = first;
                                }
                            }
                            row
                        },
                    ));
            }
        }
        Ok(Some(snapshot))
    }
}

fn timing_scope<'a>(root: Option<&'a str>, catalog: &'a [Meta]) -> HashSet<&'a str> {
    let Some(root) = root else {
        return HashSet::new();
    };
    let mut children: HashMap<&str, Vec<&str>> = HashMap::new();
    for meta in catalog {
        if !meta.parent.is_empty() {
            children
                .entry(meta.parent.as_str())
                .or_default()
                .push(&meta.id);
        }
    }
    let mut ids = HashSet::from([root]);
    let mut queue = VecDeque::from([root]);
    while let Some(parent) = queue.pop_front() {
        if let Some(children) = children.get(parent) {
            for &child in children {
                if ids.insert(child) {
                    queue.push_back(child);
                }
            }
        }
    }
    ids
}

fn poll_ledger(ledger: &mut Ledger, budget: &mut usize, limit: usize) -> bool {
    let was_unavailable = ledger.unavailable;
    ledger.checked = true;
    match ledger.poll((*budget).min(limit)) {
        Ok(scan) => {
            *budget -= scan.bytes;
            ledger.unavailable = false;
            ledger.was_loading = scan.backlog;
            scan.changed || was_unavailable
        }
        Err(err) => {
            if !was_unavailable && err.kind() == io::ErrorKind::NotFound {
                ledger.reset();
            }
            ledger.checked = true;
            ledger.unavailable = true;
            !was_unavailable
        }
    }
}

fn loading_notice(loading: bool) -> String {
    if loading {
        "正在读取本机历史，统计仍在更新".to_owned()
    } else {
        String::new()
    }
}

#[cfg(test)]
mod tests;
