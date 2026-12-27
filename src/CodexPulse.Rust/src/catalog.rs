use std::collections::{HashMap, HashSet};
use std::ffi::{c_char, c_int, c_void, CString};
use std::fs::{self, File};
use std::io::{self, BufRead, BufReader, Seek, SeekFrom};
use std::path::{Path, PathBuf};
use std::ptr;
use std::time::{Duration, Instant, SystemTime};

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Meta {
    pub id: String,
    pub file: String,
    pub name: String,
    pub project: String,
    pub parent: String,
    pub status: String,
}

fn issue(kind: io::ErrorKind, message: &str) -> io::Error {
    io::Error::new(kind, message)
}

/// Do not allow a relative CODEX_HOME to silently fall back to another directory.
pub fn data_home(configured: Option<&str>) -> io::Result<PathBuf> {
    if let Some(path) = configured.filter(|p| !p.trim().is_empty()) {
        return normal_path(path, false).ok_or_else(|| {
            issue(
                io::ErrorKind::InvalidInput,
                "请将 CODEX_HOME 指向本地绝对路径",
            )
        });
    }
    let profile = std::env::var("USERPROFILE")
        .map_err(|_| issue(io::ErrorKind::NotFound, "无法确定当前用户目录"))?;
    normal_path(&profile, false)
        .map(|path| path.join(".codex"))
        .ok_or_else(|| issue(io::ErrorKind::InvalidInput, "无法确定当前用户目录"))
}

fn normal_path(raw: &str, verbatim: bool) -> Option<PathBuf> {
    let raw = if verbatim {
        raw.strip_prefix(r"\\?\").unwrap_or(raw)
    } else {
        raw
    };
    let bytes = raw.as_bytes();
    if bytes.len() < 3
        || !bytes[0].is_ascii_alphabetic()
        || bytes[1] != b':'
        || !matches!(bytes[2], b'\\' | b'/')
    {
        return None;
    }
    let mut parts = Vec::new();
    for part in raw[3..].split(['\\', '/']) {
        match part {
            "" | "." => continue,
            ".." => {
                parts.pop()?;
            }
            _ => {
                // Exclude device names, alternate streams and ambiguous Win32 aliases.
                if part.ends_with([' ', '.'])
                    || part.chars().any(|c| c < ' ' || "<>:\"|?*".contains(c))
                    || device_name(part)
                {
                    return None;
                }
                parts.push(part);
            }
        }
    }
    let mut result = PathBuf::from(format!("{}:\\", bytes[0] as char));
    result.extend(parts);
    Some(result)
}

fn device_name(part: &str) -> bool {
    let stem = part
        .split('.')
        .next()
        .unwrap_or("")
        .trim_end()
        .to_ascii_uppercase();
    matches!(stem.as_str(), "CON" | "PRN" | "AUX" | "NUL")
        || stem
            .strip_prefix("COM")
            .or_else(|| stem.strip_prefix("LPT"))
            .is_some_and(|n| {
                matches!(
                    n,
                    "1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9" | "¹" | "²" | "³"
                )
            })
}

#[link(name = "kernel32", kind = "raw-dylib")]
extern "system" {
    fn CompareStringOrdinal(
        first: *const u16,
        first_len: c_int,
        second: *const u16,
        second_len: c_int,
        ignore_case: c_int,
    ) -> c_int;
}

fn same_component(a: &std::ffi::OsStr, b: &std::ffi::OsStr) -> bool {
    use std::os::windows::ffi::OsStrExt;
    let a: Vec<_> = a.encode_wide().collect();
    let b: Vec<_> = b.encode_wide().collect();
    unsafe {
        CompareStringOrdinal(
            a.as_ptr(),
            a.len() as c_int,
            b.as_ptr(),
            b.len() as c_int,
            1,
        ) == 2
    }
}

/// A path must be strictly below the root, compared a component at a time.
fn strictly_below(path: &Path, root: &Path) -> bool {
    let mut components = path.components();
    for part in root.components() {
        if !components
            .next()
            .is_some_and(|candidate| same_component(candidate.as_os_str(), part.as_os_str()))
        {
            return false;
        }
    }
    components.next().is_some()
}

/// Resolve junctions/symlinks in every existing prefix, including paths for
/// sessions whose JSONL has yet to be synchronized. Keep nonexistent tails.
fn final_path(path: &Path) -> Option<PathBuf> {
    let mut ancestor = path;
    let mut tail = Vec::new();
    loop {
        match fs::canonicalize(ancestor) {
            Ok(resolved) => {
                let mut result = normal_path(resolved.to_str()?, true)?;
                result.extend(tail.into_iter().rev());
                return Some(result);
            }
            Err(err) if err.kind() == io::ErrorKind::NotFound => {
                // A dangling link is also a redirect, not a missing regular file.
                if fs::symlink_metadata(ancestor).is_ok() {
                    return None;
                }
                match (ancestor.parent(), ancestor.file_name()) {
                    (Some(parent), Some(name)) => {
                        tail.push(name);
                        ancestor = parent;
                    }
                    _ => return Some(path.to_owned()),
                }
            }
            Err(_) => return None,
        }
    }
}

struct SessionPaths {
    home: PathBuf,
    resolved_home: PathBuf,
}

impl SessionPaths {
    fn new(home: &Path) -> Option<Self> {
        let home = normal_path(home.to_str()?, false)?;
        let resolved_home = final_path(&home)?;
        Some(Self {
            home,
            resolved_home,
        })
    }

    fn file(&self, raw: &str) -> Option<PathBuf> {
        let file = normal_path(raw, true)?;
        if !file.extension()?.to_str()?.eq_ignore_ascii_case("jsonl") {
            return None;
        }
        for folder in ["sessions", "archived_sessions"] {
            let root = self.home.join(folder);
            if !strictly_below(&file, &root) {
                continue;
            }
            let resolved = final_path(&file)?;
            // The configured home itself may have a different final location.
            // Paths redirected outside its two session directories are excluded.
            if strictly_below(&resolved, &self.resolved_home.join(folder)) {
                return Some(file);
            }
        }
        None
    }
}

pub fn index_path(home: &Path) -> io::Result<PathBuf> {
    let mut newest = None;
    for entry in fs::read_dir(home)? {
        let entry = entry?;
        let name = entry.file_name();
        let Some(name) = name.to_str() else { continue };
        let lower = name.to_ascii_lowercase();
        let Some(version) = lower
            .strip_prefix("state_")
            .and_then(|v| v.strip_suffix(".sqlite"))
        else {
            continue;
        };
        if !version.bytes().all(|c| c.is_ascii_digit()) {
            continue;
        }
        let Ok(version) = version.parse::<i32>() else {
            continue;
        };
        if version > 0
            && entry.file_type()?.is_file()
            && newest.as_ref().is_none_or(|(old, _)| version > *old)
        {
            newest = Some((version, entry.path()));
        }
    }
    newest.map(|(_, path)| path).ok_or_else(|| {
        issue(
            io::ErrorKind::NotFound,
            "尚未找到会话索引，请在 Codex 中打开本地聊天",
        )
    })
}

#[link(name = "winsqlite3", kind = "raw-dylib")]
extern "C" {
    fn sqlite3_open_v2(
        file: *const c_char,
        db: *mut *mut c_void,
        flags: c_int,
        vfs: *const c_char,
    ) -> c_int;
    fn sqlite3_prepare_v2(
        db: *mut c_void,
        sql: *const c_char,
        size: c_int,
        stmt: *mut *mut c_void,
        tail: *mut *const c_char,
    ) -> c_int;
    fn sqlite3_step(stmt: *mut c_void) -> c_int;
    fn sqlite3_column_text(stmt: *mut c_void, index: c_int) -> *const u8;
    fn sqlite3_column_bytes(stmt: *mut c_void, index: c_int) -> c_int;
    fn sqlite3_finalize(stmt: *mut c_void) -> c_int;
    fn sqlite3_close(db: *mut c_void) -> c_int;
}

const SQLITE_OPEN_READONLY: c_int = 1;
const SQLITE_ROW: c_int = 100;
const SQLITE_DONE: c_int = 101;

struct Database(*mut c_void);

impl Database {
    fn open(path: &Path) -> io::Result<Self> {
        Self::open_flags(path, SQLITE_OPEN_READONLY)
    }

    fn open_flags(path: &Path, flags: c_int) -> io::Result<Self> {
        let path = CString::new(
            path.to_str()
                .ok_or_else(|| issue(io::ErrorKind::InvalidInput, "会话索引路径格式无效"))?,
        )
        .map_err(|_| issue(io::ErrorKind::InvalidInput, "会话索引路径格式无效"))?;
        let mut db = Database(ptr::null_mut());
        let rc = unsafe { sqlite3_open_v2(path.as_ptr(), &mut db.0, flags, ptr::null()) };
        if rc != 0 {
            return Err(issue(
                io::ErrorKind::Other,
                "会话索引无法打开，请检查本地目录的读取权限",
            ));
        }
        Ok(db)
    }

    fn prepare(&self, sql: &str) -> io::Result<Statement<'_>> {
        let sql = CString::new(sql)
            .map_err(|_| issue(io::ErrorKind::InvalidInput, "会话索引查询格式无效"))?;
        let mut stmt = Statement {
            raw: ptr::null_mut(),
            _db: self,
        };
        let rc =
            unsafe { sqlite3_prepare_v2(self.0, sql.as_ptr(), -1, &mut stmt.raw, ptr::null_mut()) };
        if rc != 0 || stmt.raw.is_null() {
            return Err(issue(
                io::ErrorKind::Other,
                "会话索引暂不可用，稍后会自动重试",
            ));
        }
        Ok(stmt)
    }

    fn columns(&self, query: &str) -> io::Result<HashSet<String>> {
        let mut stmt = self.prepare(query)?;
        let mut columns = HashSet::new();
        while stmt.next()? {
            columns.insert(stmt.get(1).to_ascii_lowercase());
        }
        Ok(columns)
    }
}

impl Drop for Database {
    fn drop(&mut self) {
        if !self.0.is_null() {
            unsafe { sqlite3_close(self.0) };
        }
    }
}

struct Statement<'db> {
    raw: *mut c_void,
    _db: &'db Database,
}

impl Statement<'_> {
    fn next(&mut self) -> io::Result<bool> {
        match unsafe { sqlite3_step(self.raw) } {
            SQLITE_ROW => Ok(true),
            SQLITE_DONE => Ok(false),
            _ => Err(issue(io::ErrorKind::Other, "索引读取中断，稍后会自动重试")),
        }
    }

    fn get(&self, column: c_int) -> String {
        unsafe {
            let data = sqlite3_column_text(self.raw, column);
            if data.is_null() {
                return String::new();
            }
            let len = sqlite3_column_bytes(self.raw, column) as usize;
            String::from_utf8_lossy(std::slice::from_raw_parts(data, len)).into_owned()
        }
    }
}

impl Drop for Statement<'_> {
    fn drop(&mut self) {
        if !self.raw.is_null() {
            unsafe { sqlite3_finalize(self.raw) };
        }
    }
}

/// Older index schemas may omit title, cwd and spawn edges. All SQL fragments
/// come from code; only schema presence selects them.
fn query(db: &Database) -> io::Result<String> {
    let fields = db.columns("PRAGMA table_info(threads)")?;
    if !fields.contains("id") || !fields.contains("rollout_path") {
        return Err(issue(
            io::ErrorKind::InvalidData,
            "当前 Codex 会话索引格式暂不支持",
        ));
    }
    let edges = db.columns("PRAGMA table_info(thread_spawn_edges)")?;
    let join = edges.contains("parent_thread_id") && edges.contains("child_thread_id");
    let name = if fields.contains("name") {
        "nullif(t.name,'')"
    } else {
        "NULL"
    };
    let title = if fields.contains("title") {
        "nullif(t.title,'')"
    } else {
        "NULL"
    };
    let project = if fields.contains("cwd") {
        "t.cwd"
    } else {
        "NULL"
    };
    let parent = if join { "e.parent_thread_id" } else { "NULL" };
    let status = if join && edges.contains("status") {
        "e.status"
    } else {
        "NULL"
    };
    let join = if join {
        " LEFT JOIN thread_spawn_edges e ON t.id=e.child_thread_id"
    } else {
        ""
    };
    let order = if fields.contains("updated_at") {
        " ORDER BY t.updated_at DESC"
    } else {
        ""
    };
    Ok(format!("SELECT t.id,t.rollout_path,substr(coalesce({name},{title},'未命名会话'),1,60),{project},{parent},{status} FROM threads t{join}{order}"))
}

/// Read the most recent local Codex SQLite index without creating a database
/// or executing write SQL. Missing session files remain visible in the index.
pub fn read(home: &Path) -> io::Result<Vec<Meta>> {
    let paths = SessionPaths::new(home).ok_or_else(|| {
        issue(
            io::ErrorKind::InvalidInput,
            "请将 CODEX_HOME 指向本地绝对路径",
        )
    })?;
    let db = Database::open(&index_path(&paths.home)?)?;
    let mut stmt = db.prepare(&query(&db)?)?;
    let mut result = Vec::new();
    let mut seen = HashSet::new();
    while stmt.next()? {
        let id = stmt.get(0);
        if id.is_empty() || seen.contains(&id) {
            continue;
        }
        let Some(file) = paths.file(&stmt.get(1)) else {
            continue;
        };
        seen.insert(id.clone());
        result.push(Meta {
            id,
            file: file.to_string_lossy().into_owned(),
            name: stmt.get(2).replace(['\r', '\n'], " "),
            project: stmt
                .get(3)
                .rsplit(['\\', '/'])
                .next()
                .unwrap_or("")
                .to_owned(),
            parent: stmt.get(4),
            status: stmt.get(5),
        });
    }
    Ok(result)
}

const PACKAGED_LOCAL: &str = r"Packages\OpenAI.Codex_2p2nqsd0c76g0\LocalCache\Local";

fn collect_logs(dir: &Path, marker: &str, files: &mut Vec<(PathBuf, SystemTime)>) {
    let Ok(entries) = fs::read_dir(dir) else {
        return;
    };
    for entry in entries.flatten() {
        let Ok(kind) = entry.file_type() else {
            continue;
        };
        if kind.is_dir() {
            collect_logs(&entry.path(), marker, files);
        } else if kind.is_file() {
            let name = entry.file_name().to_string_lossy().to_ascii_lowercase();
            if name.starts_with("codex-desktop-") && name.ends_with(".log") && name.contains(marker)
            {
                let modified = entry
                    .metadata()
                    .and_then(|m| m.modified())
                    .unwrap_or(SystemTime::UNIX_EPOCH);
                files.push((entry.path(), modified));
            }
        }
    }
}

/// Include both packaged and unpackaged locations, as a scheduled task may
/// receive a different LocalApplicationData mapping from a packaged process.
pub fn log_files(local: &Path, process: u32) -> Vec<PathBuf> {
    if process == 0 {
        return Vec::new();
    }
    let mut files = Vec::new();
    let marker = format!("-{process}-t0-");
    for base in [local.join(PACKAGED_LOCAL), local.to_owned()] {
        collect_logs(&base.join(r"Codex\Logs"), &marker, &mut files);
    }
    files.sort_by_key(|item| std::cmp::Reverse(item.1));
    let mut seen = HashSet::new();
    let mut newest: Vec<_> = files
        .into_iter()
        .filter(|(p, _)| {
            seen.insert(
                p.file_name()
                    .unwrap_or_default()
                    .to_string_lossy()
                    .to_ascii_lowercase(),
            )
        })
        .take(6)
        .map(|(path, _)| path)
        .collect();
    newest.reverse();
    newest
}

#[derive(Default)]
pub struct Route {
    offsets: HashMap<PathBuf, u64>,
    windows: HashMap<String, (String, String)>,
    focus: String,
    focus_stamp: String,
    pid: u32,
    scan: Option<Instant>,
    paths: Vec<PathBuf>,
}

fn local_session(path: &str) -> String {
    let id = path
        .strip_prefix("/local/")
        .unwrap_or("")
        .split(['/', '?', '#'])
        .next()
        .unwrap_or("");
    if id.len() != 36
        || !id.bytes().enumerate().all(|(i, b)| {
            if matches!(i, 8 | 13 | 18 | 23) {
                b == b'-'
            } else {
                b.is_ascii_hexdigit()
            }
        })
    {
        return String::new();
    }
    id.to_ascii_lowercase()
}

fn window_id(tail: &str) -> Option<&str> {
    let end = tail.bytes().take_while(u8::is_ascii_digit).count();
    (end > 0).then(|| &tail[..end])
}

impl Route {
    pub fn take(&mut self, line: &str) {
        let Some(stamp) = line.get(..24) else { return };
        if line.contains("IAB_LIFECYCLE received browser sidebar owner sync ") {
            if let Some((path, tail)) = line
                .split_once("ownerRoutePath=")
                .and_then(|(_, rest)| rest.split_once(" windowId="))
            {
                if let Some(win) = window_id(tail)
                    .filter(|_| !path.is_empty() && !path.contains(char::is_whitespace))
                {
                    if self
                        .windows
                        .get(win)
                        .is_none_or(|(old, _)| stamp >= old.as_str())
                    {
                        self.windows
                            .insert(win.to_owned(), (stamp.to_owned(), local_session(path)));
                    }
                }
            }
        }
        if stamp >= self.focus_stamp.as_str() {
            if let Some(win) = line
                .split_once(
                    "rendererWindowAppearance=primary rendererWindowFocused=true rendererWindowId=",
                )
                .and_then(|(_, tail)| window_id(tail))
            {
                self.focus = win.to_owned();
                self.focus_stamp = stamp.to_owned();
            }
        }
    }

    pub fn current(&self) -> &str {
        if let Some((_, id)) = self.windows.get(&self.focus) {
            id
        } else if self.focus.is_empty() && self.windows.len() == 1 {
            self.windows
                .values()
                .next()
                .map_or("", |(_, id)| id.as_str())
        } else {
            ""
        }
    }

    /// Consume complete lines only, preserving an incomplete append for retry.
    fn poll_file(&mut self, path: &Path) -> io::Result<()> {
        let mut file = File::open(path)?;
        let len = file.metadata()?.len();
        let previous = self.offsets.get(path).copied().unwrap_or(0);
        if previous == len {
            return Ok(());
        }
        let mut complete = if previous < len { previous } else { 0 };
        file.seek(SeekFrom::Start(complete))?;
        let mut reader = BufReader::with_capacity(65_536, file);
        let mut line = Vec::new();
        let mut skipped = false;
        let mut position = complete;
        loop {
            let buf = reader.fill_buf()?;
            if buf.is_empty() {
                break;
            }
            let end = buf.iter().position(|b| *b == b'\n');
            let bytes = end.unwrap_or(buf.len());
            if !skipped && line.len() + bytes <= 16 * 1024 * 1024 {
                line.extend_from_slice(&buf[..bytes]);
            } else {
                skipped = true;
            }
            let consumed = bytes + usize::from(end.is_some());
            reader.consume(consumed);
            position += consumed as u64;
            if end.is_some() {
                if !skipped {
                    let line = line.strip_prefix(&[0xef, 0xbb, 0xbf]).unwrap_or(&line);
                    self.take(&String::from_utf8_lossy(line));
                }
                line.clear();
                skipped = false;
                complete = position;
            }
        }
        self.offsets.insert(path.to_owned(), complete);
        Ok(())
    }

    pub fn read(&mut self, local: &Path, process: u32) -> io::Result<String> {
        if process != self.pid {
            *self = Route {
                pid: process,
                ..Self::default()
            };
        }
        if process == 0 {
            return Ok(String::new());
        }
        let now = Instant::now();
        if self.scan.is_none_or(|deadline| now >= deadline) {
            self.paths = log_files(local, process);
            self.scan = Some(now + Duration::from_secs(6));
        }
        for path in self.paths.clone() {
            match self.poll_file(&path) {
                Ok(()) => {}
                Err(err) if err.kind() == io::ErrorKind::NotFound => {
                    self.offsets.remove(&path);
                    self.scan = None;
                }
                Err(err) => return Err(err),
            }
        }
        Ok(self.current().to_owned())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;
    use std::sync::atomic::{AtomicU32, Ordering};

    const PARENT: &str = "11111111-1111-1111-1111-111111111111";
    const CHILD: &str = "22222222-2222-2222-2222-222222222222";

    // Isolated synthetic fixtures under the repository artifacts directory.
    fn fixture() -> PathBuf {
        static NEXT: AtomicU32 = AtomicU32::new(0);
        let root = option_env!("CARGO_MANIFEST_DIR")
            .map(|manifest| PathBuf::from(manifest).join("../.."))
            .unwrap_or_else(|| std::env::current_dir().unwrap());
        let dir = root.join("artifacts/rust-catalog").join(format!(
            "fixture-{}-{}-{}",
            std::process::id(),
            SystemTime::now()
                .duration_since(SystemTime::UNIX_EPOCH)
                .unwrap()
                .as_nanos(),
            NEXT.fetch_add(1, Ordering::Relaxed)
        ));
        fs::create_dir_all(&dir).unwrap();
        normal_path(dir.to_str().unwrap(), false).unwrap()
    }

    fn execute(db: &Database, sql: &str) {
        let mut stmt = db.prepare(sql).unwrap();
        assert!(!stmt.next().unwrap());
    }

    #[test]
    fn paths_are_local_and_inside_sessions() {
        let home = fixture();
        let text = home.to_str().unwrap();
        let paths = SessionPaths::new(&home).unwrap();
        assert!(data_home(Some(r"..\other")).is_err());
        assert!(data_home(Some(r"\\host\share\home")).is_err());
        for accept in [
            format!(r"\\?\{text}\sessions\one.JSONL"),
            format!(r"{text}\archived_sessions\old.jsonl"),
        ] {
            assert!(paths.file(&accept).is_some(), "{accept}");
        }
        for reject in [
            format!(r"{text}\sessions\..\not-a-session.jsonl"),
            format!(r"{text}\sessions2\other.jsonl"),
            format!(r"{text}\sessions\log.txt:alias.jsonl"),
            format!(r"{text}\sessions\NUL.jsonl"),
            format!(r"{text}\sessions\sub.\a.jsonl"),
            r"\\example\share\sample.jsonl".to_owned(),
        ] {
            assert!(paths.file(&reject).is_none(), "{reject}");
        }
    }

    #[test]
    fn modern_and_older_indexes_and_read_only_sql() {
        let home = fixture();
        let text = home.to_str().unwrap().replace('\'', "''");
        {
            let db = Database::open_flags(&home.join("state_2.sqlite"), 2 | 4).unwrap();
            execute(
                &db,
                "CREATE TABLE threads(id,rollout_path,title,name,cwd,updated_at)",
            );
            execute(
                &db,
                "CREATE TABLE thread_spawn_edges(parent_thread_id,child_thread_id,status)",
            );
            execute(&db, &format!("INSERT INTO threads VALUES ('{PARENT}','{text}\\sessions\\one.jsonl','title','new\nname','D:\\sample\\project',9),('{CHILD}','{text}\\archived_sessions\\old.jsonl','old title','','',8),('bad','{text}\\sessions2\\fake.jsonl','hidden','','',7)"));
            execute(
                &db,
                &format!(
                    "INSERT INTO thread_spawn_edges VALUES ('{PARENT}','{CHILD}','completed')"
                ),
            );
        }
        fs::write(home.join("state_1.sqlite"), b"older version").unwrap();
        fs::write(home.join("state_999.sqlite-wal"), b"not a database").unwrap();
        let before = fs::read(home.join("state_2.sqlite")).unwrap();
        let rows = read(&home).unwrap();
        assert_eq!(rows.len(), 2);
        assert_eq!(
            (&rows[0].id[..], &rows[0].name[..], &rows[0].project[..]),
            (PARENT, "new name", "project")
        );
        assert_eq!(
            (
                &rows[1].id[..],
                &rows[1].parent[..],
                &rows[1].status[..],
                &rows[1].name[..]
            ),
            (CHILD, PARENT, "completed", "old title")
        );
        assert_eq!(before, fs::read(home.join("state_2.sqlite")).unwrap());
        let db = Database::open(&home.join("state_2.sqlite")).unwrap();
        assert!(db.prepare("DELETE FROM threads").unwrap().next().is_err());
        drop(db);
        {
            let db = Database::open_flags(&home.join("state_10.sqlite"), 2 | 4).unwrap();
            execute(&db, "CREATE TABLE threads(id,rollout_path)");
            execute(
                &db,
                &format!("INSERT INTO threads VALUES ('legacy','{text}\\sessions\\legacy.jsonl')"),
            );
        }
        let rows = read(&home).unwrap();
        assert_eq!(rows.len(), 1);
        assert_eq!(
            (&rows[0].id[..], &rows[0].name[..], &rows[0].parent[..]),
            ("legacy", "未命名会话", "")
        );
    }

    fn owner(second: u32, id: &str, win: u32) -> String {
        format!("2026-01-01T10:00:{second:02}.000Z IAB_LIFECYCLE received browser sidebar owner sync ownerRoutePath={id} windowId={win}")
    }

    #[test]
    fn focus_respects_window_and_event_order() {
        let mut route = Route::default();
        route.take(&owner(1, &format!("/local/{PARENT}"), 1));
        assert_eq!(route.current(), PARENT);
        route.take(&owner(2, &format!("/local/{CHILD}?test=1"), 2));
        assert!(route.current().is_empty());
        route.take("2026-01-01T10:00:04.000Z rendererWindowAppearance=primary rendererWindowFocused=true rendererWindowId=2");
        route.take("2026-01-01T10:00:03.000Z rendererWindowAppearance=primary rendererWindowFocused=true rendererWindowId=1");
        assert_eq!(route.current(), CHILD);
        route.take(&owner(5, "/settings", 2));
        route.take(&owner(4, &format!("/local/{CHILD}"), 2));
        assert!(route.current().is_empty());
    }

    #[test]
    fn route_retries_partial_log_and_clears_on_pid_change() {
        let local = fixture();
        let logs = local.join(r"Codex\Logs");
        fs::create_dir_all(&logs).unwrap();
        let log = logs.join("codex-desktop-test-42-t0-1.log");
        fs::write(&log, owner(1, &format!("/local/{PARENT}"), 1)).unwrap();
        let mut route = Route::default();
        assert_eq!(route.read(&local, 42).unwrap(), "");
        fs::OpenOptions::new()
            .append(true)
            .open(&log)
            .unwrap()
            .write_all(b"\r\n")
            .unwrap();
        assert_eq!(route.read(&local, 42).unwrap(), PARENT);
        fs::OpenOptions::new()
            .append(true)
            .open(&log)
            .unwrap()
            .write_all(format!("{}\n", owner(2, "/settings", 1)).as_bytes())
            .unwrap();
        assert_eq!(route.read(&local, 42).unwrap(), "");
        fs::write(
            &log,
            format!("{}\n", owner(3, &format!("/local/{CHILD}"), 1)),
        )
        .unwrap();
        assert_eq!(route.read(&local, 42).unwrap(), CHILD);
        assert_eq!(route.read(&local, 43).unwrap(), "");
    }
}
