use crate::model::Row;
use std::collections::{HashMap, HashSet};
use std::ffi::{c_char, c_int, c_void, CString};
use std::fs;
use std::io::ErrorKind;
use std::path::{Path, PathBuf};
use std::ptr;
use std::time::{Duration, Instant, SystemTime};

#[derive(Clone, Debug, PartialEq, Eq)]
struct RequestSample {
    session: String,
    conversation: String,
    model: String,
    input: Option<u64>,
    output: Option<u64>,
    duration: Option<u64>,
    first: Option<u64>,
}

impl RequestSample {
    fn matched(&self, row: &Row, require_owner: bool) -> Option<(u64, Option<u64>)> {
        // 精确响应 ID 之外，同时验证步骤的原始会话、模型和用量。
        let owner = if self.conversation.is_empty() {
            &self.session
        } else {
            &self.conversation
        };
        if (require_owner && owner.is_empty())
            || (!owner.is_empty() && owner != &row.session_id)
            || (!self.model.is_empty()
                && !row.model.is_empty()
                && !self.model.eq_ignore_ascii_case(&row.model))
            || self.input.is_none()
            || self.output.is_none()
            || self.input != row.input
            || self.output != row.output
        {
            return None;
        }
        let duration = self.duration.filter(|duration| *duration > 0)?;
        Some((duration, self.first.filter(|first| *first <= duration)))
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
struct Stamp {
    db: Option<(SystemTime, u64)>,
    wal: Option<(SystemTime, u64)>,
}

impl Stamp {
    fn read(path: &Path) -> std::io::Result<Self> {
        fn metadata(path: &Path) -> std::io::Result<Option<(SystemTime, u64)>> {
            match fs::metadata(path) {
                Ok(meta) => Ok(Some((meta.modified()?, meta.len()))),
                Err(error) if error.kind() == ErrorKind::NotFound => Ok(None),
                Err(error) => Err(error),
            }
        }

        let mut wal = path.as_os_str().to_owned();
        wal.push("-wal");
        Ok(Self {
            db: metadata(path)?,
            wal: metadata(Path::new(&wal))?,
        })
    }
}

#[derive(Default)]
pub(super) struct TimingIndex {
    samples: HashMap<String, RequestSample>,
    previous: Vec<String>,
    path: Option<PathBuf>,
    stamp: Option<Stamp>,
    refresh_at: Option<Instant>,
    fast_until: Option<Instant>,
}

impl TimingIndex {
    pub(super) fn refresh(&mut self, path: &Path, responses: &[&str]) -> bool {
        let mut ids: Vec<&str> = responses
            .iter()
            .copied()
            .filter(|id| {
                !id.is_empty()
                    && id.encode_utf16().count() <= 256
                    && !id.starts_with("legacy-")
                    && !id.contains('\0')
            })
            .collect();
        ids.sort_unstable();
        ids.dedup();
        let mut changed = false;
        let now = Instant::now();
        let scope_changed = self.previous != ids;

        // 切换数据源、选中任务或活动会话后，只保留本次范围内已经验证的读数。
        if self.path.as_deref() != Some(path) {
            changed = !self.samples.is_empty();
            self.samples.clear();
            self.path = Some(path.to_owned());
            self.refresh_at = None;
            self.stamp = None;
            self.fast_until = Some(now + Duration::from_secs(15));
        } else if scope_changed {
            let count = self.samples.len();
            self.samples
                .retain(|id, _| ids.binary_search(&id.as_str()).is_ok());
            changed = self.samples.len() != count;
            self.fast_until = Some(now + Duration::from_secs(15));
        }

        let stamp = (!ids.is_empty()).then(|| Stamp::read(path).ok()).flatten();
        if !scope_changed && self.stamp == stamp && self.refresh_at.is_some_and(|at| now < at) {
            return changed;
        }
        let next = if ids.is_empty() || stamp.as_ref().is_some_and(|s| s.db.is_none()) {
            Some(HashMap::new())
        } else if stamp.is_some() {
            Database::open(path, 1).and_then(|db| read_samples(&db, &ids))
        } else {
            None
        };
        // 范围有新步骤时短暂快速重查。文件占用时保留上次已确认的值。
        // 不只依赖 mtime，Windows WAL 写入过程中修改时间可能延迟更新。
        let waiting = next.as_ref().is_none_or(|records| {
            self.fast_until.is_some_and(|until| now < until)
                && ids.iter().any(|id| {
                    records.get(*id).is_none_or(|sample| {
                        sample
                            .first
                            .zip(sample.duration)
                            .is_none_or(|(first, duration)| first > duration)
                    })
                })
        });
        self.refresh_at = Some(
            now + if waiting {
                Duration::from_secs(2)
            } else {
                Duration::from_secs(15)
            },
        );
        if scope_changed {
            self.previous = ids.into_iter().map(str::to_owned).collect();
        }
        self.stamp = stamp;
        if let Some(next) = next {
            if next != self.samples {
                self.samples = next;
                changed = true;
            }
        }
        changed
    }

    pub(super) fn matched(
        &self,
        response: &str,
        row: &Row,
        require_owner: bool,
    ) -> Option<(u64, Option<u64>)> {
        self.samples.get(response)?.matched(row, require_owner)
    }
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
    fn sqlite3_bind_text(
        stmt: *mut c_void,
        index: c_int,
        bytes: *const c_char,
        size: c_int,
        destructor: Option<unsafe extern "C" fn(*mut c_void)>,
    ) -> c_int;
    fn sqlite3_step(stmt: *mut c_void) -> c_int;
    fn sqlite3_column_text(stmt: *mut c_void, column: c_int) -> *const u8;
    fn sqlite3_column_bytes(stmt: *mut c_void, column: c_int) -> c_int;
    fn sqlite3_column_type(stmt: *mut c_void, column: c_int) -> c_int;
    fn sqlite3_column_int64(stmt: *mut c_void, column: c_int) -> i64;
    fn sqlite3_finalize(stmt: *mut c_void) -> c_int;
    fn sqlite3_close(db: *mut c_void) -> c_int;
}

struct Database(*mut c_void);

impl Database {
    fn open(path: &Path, flags: c_int) -> Option<Self> {
        let file = CString::new(path.to_str()?).ok()?;
        let mut db = Self(ptr::null_mut());
        let rc = unsafe { sqlite3_open_v2(file.as_ptr(), &mut db.0, flags, ptr::null()) };
        (rc == 0 && !db.0.is_null()).then_some(db)
    }

    fn prepare(&self, sql: &str) -> Option<Statement<'_>> {
        let sql = CString::new(sql).ok()?;
        let mut statement = Statement {
            raw: ptr::null_mut(),
            _db: self,
        };
        let rc = unsafe {
            sqlite3_prepare_v2(
                self.0,
                sql.as_ptr(),
                -1,
                &mut statement.raw,
                ptr::null_mut(),
            )
        };
        (rc == 0 && !statement.raw.is_null()).then_some(statement)
    }

    fn execute(&self, sql: &str) -> Option<()> {
        let statement = self.prepare(sql)?;
        (unsafe { sqlite3_step(statement.raw) } == 101).then_some(())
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
    fn text(&self, column: c_int) -> String {
        unsafe {
            let data = sqlite3_column_text(self.raw, column);
            if data.is_null() {
                return String::new();
            }
            let size = sqlite3_column_bytes(self.raw, column) as usize;
            String::from_utf8_lossy(std::slice::from_raw_parts(data, size)).into_owned()
        }
    }

    fn number(&self, column: c_int) -> Option<u64> {
        unsafe {
            if sqlite3_column_type(self.raw, column) != 1 {
                return None;
            }
            u64::try_from(sqlite3_column_int64(self.raw, column)).ok()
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

fn read_samples(db: &Database, ids: &[&str]) -> Option<HashMap<String, RequestSample>> {
    let mut samples = HashMap::new();
    let mut ambiguous = HashSet::new();
    // 单次读取一致的 SQLite 快照；跨批次出现写入也不会混合不同版本。
    db.execute("BEGIN")?;
    for batch in ids.chunks(256) {
        let query = format!(
            "SELECT request_id,session_id,conversation_id,model,input_tokens,output_tokens,\
             latency_ms,latency_first_token_ms FROM request_logs \
             WHERE status='success' AND deleted_at IS NULL AND request_kind='normal' \
             AND request_id COLLATE BINARY IN ({})",
            vec!["?"; batch.len()].join(",")
        );
        // SQLITE_STATIC 在语句 finalize 之前有效，batch 持有全部绑定字符串。
        // 传入明确字节长度，不依赖源字符串的 NUL 终止字符。
        let statement = db.prepare(&query)?;
        for (i, value) in batch.iter().enumerate() {
            let rc = unsafe {
                sqlite3_bind_text(
                    statement.raw,
                    i as c_int + 1,
                    value.as_ptr().cast(),
                    value.len() as c_int,
                    None,
                )
            };
            if rc != 0 {
                return None;
            }
        }
        loop {
            match unsafe { sqlite3_step(statement.raw) } {
                101 => break,
                100 => {
                    let id = statement.text(0);
                    let sample = RequestSample {
                        session: statement.text(1),
                        conversation: statement.text(2),
                        model: statement.text(3),
                        input: statement.number(4),
                        output: statement.number(5),
                        duration: statement.number(6),
                        first: statement.number(7),
                    };
                    if samples.insert(id.clone(), sample).is_some() {
                        ambiguous.insert(id);
                    }
                }
                _ => return None,
            }
        }
    }
    db.execute("COMMIT")?;
    samples.retain(|id, _| !ambiguous.contains(id));
    Some(samples)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn init_db(path: &Path) -> Database {
        let db = Database::open(path, 6).unwrap();
        db.execute("CREATE TABLE request_logs(request_id TEXT COLLATE NOCASE,session_id,conversation_id,model,\
                    input_tokens,output_tokens,latency_ms,latency_first_token_ms,status,deleted_at,request_kind)")
            .unwrap();
        db
    }

    fn row() -> Row {
        Row {
            session_id: "owner".into(),
            model: "GPT-6.3-ASTRA".into(),
            input: Some(40),
            output: Some(10),
            ..Row::default()
        }
    }

    #[test]
    fn query_parameterized_matching_and_ambiguity() {
        let db = init_db(Path::new(":memory:"));
        db.execute(
            "INSERT INTO request_logs VALUES
            ('resp''1','different','owner','gpt-6.3-astra',40,10,1000,0,'success',NULL,'normal'),
            ('duplicate','owner','','',40,10,2000,100,'success',NULL,'normal'),
            ('duplicate','owner','','',40,10,2000,100,'success',NULL,'normal'),
            ('missing','owner','','',40,10,3000,NULL,'success',NULL,'normal'),
            ('unowned','','','',40,10,3000,NULL,'success',NULL,'normal'),
            ('bad_first','owner','','',40,10,3000,3001,'success',NULL,'normal'),
            ('bad_num','owner','','',NULL,10,3000,100,'success',NULL,'normal'),
            ('bad_duration','owner','','',40,10,0,0,'success',NULL,'normal'),
            ('filtered','owner','','',40,10,3000,100,'failure',NULL,'normal'),
            ('deleted','owner','','',40,10,3000,100,'success',1,'normal'),
            ('warmup','owner','','',40,10,3000,100,'success',NULL,'warmup')",
        )
        .unwrap();
        let pad: Vec<String> = (0..256).map(|i| format!("unmatched-{i}")).collect();
        let mut ids: Vec<&str> = pad.iter().map(String::as_str).collect();
        ids.extend([
            "resp'1",
            "duplicate",
            "missing",
            "unowned",
            "bad_first",
            "bad_num",
            "bad_duration",
            "filtered",
            "deleted",
            "warmup",
        ]);
        let samples = read_samples(&db, &ids).unwrap();
        let index = TimingIndex {
            samples,
            ..Default::default()
        };
        assert_eq!(index.matched("resp'1", &row(), true), Some((1000, Some(0))));
        assert_eq!(index.matched("missing", &row(), false), Some((3000, None)));
        assert_eq!(
            index.matched("bad_first", &row(), false),
            Some((3000, None))
        );
        assert_eq!(index.matched("unowned", &row(), false), Some((3000, None)));
        assert_eq!(index.matched("unowned", &row(), true), None);
        for id in [
            "duplicate",
            "filtered",
            "deleted",
            "warmup",
            "bad_num",
            "bad_duration",
        ] {
            assert_eq!(index.matched(id, &row(), false), None);
        }
        let mut wrong = row();
        wrong.session_id = "different".into();
        assert_eq!(index.matched("resp'1", &wrong, false), None);
        wrong = row();
        wrong.model = "other".into();
        assert_eq!(index.matched("resp'1", &wrong, false), None);
        wrong = row();
        wrong.output = Some(11);
        assert_eq!(index.matched("resp'1", &wrong, false), None);
    }

    #[test]
    fn cache_refresh_preserves_then_replaces_late_first_token() {
        let nonce = SystemTime::now()
            .duration_since(SystemTime::UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        let path = std::env::temp_dir().join(format!(
            "pulse-rust-timing-{}-{nonce}.sqlite",
            std::process::id()
        ));
        struct Cleanup(PathBuf);
        impl Drop for Cleanup {
            fn drop(&mut self) {
                let _ = fs::remove_file(&self.0);
            }
        }
        let _cleanup = Cleanup(path.clone());
        let db = init_db(&path);
        db.execute(
            "INSERT INTO request_logs VALUES
            ('late','owner','','',40,10,3000,NULL,'success',NULL,'normal')",
        )
        .unwrap();
        let ids = ["late", "late", "legacy-synthetic", ""];
        let mut index = TimingIndex::default();
        assert!(index.refresh(&path, &ids));
        assert_eq!(index.matched("late", &row(), false), Some((3000, None)));
        assert!(!index.refresh(&path, &ids));

        // 排他写锁使读取失败，已有匹配暂时保留。
        db.execute("BEGIN EXCLUSIVE").unwrap();
        index.refresh_at = None;
        assert!(!index.refresh(&path, &ids));
        assert_eq!(index.matched("late", &row(), false), Some((3000, None)));
        db.execute("UPDATE request_logs SET latency_first_token_ms=123 WHERE request_id='late'")
            .unwrap();
        db.execute("COMMIT").unwrap();
        index.refresh_at = None;
        assert!(index.refresh(&path, &ids));
        assert_eq!(
            index.matched("late", &row(), false),
            Some((3000, Some(123)))
        );
        assert!(index.refresh(&path, &[]));
        assert_eq!(index.matched("late", &row(), false), None);
    }
}
