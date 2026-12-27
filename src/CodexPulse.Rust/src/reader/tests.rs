use super::*;
use serde_json::{json, Value};
use std::fs::{self, OpenOptions};
use std::io::Write;
use std::path::Path;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::time::{SystemTime, UNIX_EPOCH};

const MODEL: &str = "gpt-6.3-astra";
const STAMP: &str = "2026-01-01T12:00:00.000Z";

fn fixture() -> PathBuf {
    static COUNT: AtomicUsize = AtomicUsize::new(0);
    let root = Path::new(env!("CARGO_MANIFEST_DIR")).join("../../artifacts/rust-reader");
    fs::create_dir_all(&root).unwrap();
    let stamp = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap()
        .as_nanos();
    let file = root.join(format!(
        "reader-{}-{stamp}-{}.jsonl",
        std::process::id(),
        COUNT.fetch_add(1, Ordering::Relaxed)
    ));
    OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(&file)
        .unwrap();
    file
}

fn line(kind: &str, payload: Value) -> String {
    format!(
        "{}\r\n",
        json!({ "type": kind, "timestamp": STAMP, "payload": payload })
    )
}

fn append(path: &Path, contents: &[u8]) {
    OpenOptions::new()
        .append(true)
        .open(path)
        .unwrap()
        .write_all(contents)
        .unwrap();
}

fn record(thread: &str, turn: &str, response: &str, fields: Value) -> String {
    line(
        "token_usage_record",
        json!({
            "thread_id": thread, "turn_id": turn, "response_id": response, "model": MODEL, "usage": fields
        }),
    )
}

fn usage(input: u64) -> Value {
    json!({"input_tokens": input, "cached_input_tokens": 60, "output_tokens": 20,
        "reasoning_output_tokens": 4, "total_tokens": input + 20})
}

#[test]
fn inherited_history_counts_skipped_lines_and_preserves_incomplete_utf8() {
    let path = fixture();
    let mut file = b"\xef\xbb\xbf".to_vec();
    file.extend_from_slice(
        line(
            "session_meta",
            json!({
                "id": "child", "parent_thread_id": "parent", "subagent_history_start_ordinal": 5
            }),
        )
        .as_bytes(),
    );
    file.extend_from_slice(
        line(
            "session_meta",
            json!({
                "id": "parent", "subagent_history_start_ordinal": 99
            }),
        )
        .as_bytes(),
    );
    file.extend_from_slice(line("world_state", json!({"body": "x".repeat(70_000)})).as_bytes());
    file.extend_from_slice(b"{bad json}\n");
    file.extend_from_slice(record("parent", "turn", "same", usage(100)).as_bytes());
    let own = line(
        "token_usage_record",
        json!({
            "thread_id": "child", "turn_id": "turn", "response_id": "same", "model": "模型", "usage": usage(100)
        }),
    );
    let split = own.find('模').unwrap() + 1;
    file.extend_from_slice(&own.as_bytes()[..split]);
    append(&path, &file);
    let mut reader = Reader::new(path.clone());
    let first = reader.poll().unwrap().unwrap();
    assert_eq!(first.sessions[0].parent.as_deref(), Some("parent"));
    assert!(first.rows.is_empty());
    assert!(reader.poll().unwrap().is_none());

    append(&path, &own.as_bytes()[split..]);
    append(&path, own.as_bytes());
    append(
        &path,
        record("parent", "turn", "foreign", usage(100)).as_bytes(),
    );
    let current = reader.poll().unwrap().unwrap();
    assert_eq!(current.rows.len(), 1);
    assert_eq!(current.rows[0].session_id, "child");
    assert_eq!(current.rows[0].model, "模型");
    assert_eq!(current.rows[0].step, 1);
    assert!(reader.poll().unwrap().is_none());
}

#[test]
fn late_usage_keeps_its_round_and_only_actual_session_metrics_are_filled() {
    let path = fixture();
    let mut file = line("session_meta", json!({"id": "root"}));
    let start = |turn| {
        line(
            "event_msg",
            json!({"type":"task_started", "turn_id":turn, "model_context_window":1000}),
        )
    };
    let profile = |turn, effort| {
        line(
            "turn_context",
            json!({"turn_id":turn, "effort":effort, "model":MODEL}),
        )
    };
    let finish = |turn, first| {
        line(
            "event_msg",
            json!({"type":"task_complete", "turn_id":turn,
        "duration_ms":2000, "time_to_first_token_ms":first}),
        )
    };
    file += &start("a");
    file += &profile("a", " Medium ");
    file += &record("root", "a", "one", usage(272000));
    file += &finish("a", 0);
    file += &start("b");
    file += &profile("b", "xhigh");
    file += &line(
        "event_msg",
        json!({"type":"item_completed", "item":{"type":"AgentMessage"},
        "content_token_count":74, "started_at_ms":1000, "completed_at_ms":3707}),
    );
    file += &record("root", "b", "two", usage(272001));
    file += &finish("a", 1000);
    append(&path, file.as_bytes());
    let mut reader = Reader::new(path.clone());
    let before = reader.poll().unwrap().unwrap();
    assert_eq!(before.sessions[0].context_tokens, Some(272021));
    append(
        &path,
        line(
            "token_usage_record",
            json!({"thread_id":"root","turn_id":"a",
            "response_id":"late","usage":{"input_tokens":2,"cached_input_tokens":3,
                "output_tokens":4,"reasoning_output_tokens":8,"total_tokens":70}}),
        )
        .as_bytes(),
    );
    let first = reader.poll().unwrap().unwrap();
    assert_eq!(first.sessions[0].turn_first_ms, Some(0));
    assert_eq!(first.sessions[0].context_window, Some(1000));
    assert_eq!(first.sessions[0].context_tokens, Some(272021));
    assert!((first.sessions[0].message_tps.unwrap() - 27.34).abs() < 0.01);
    assert_eq!(
        first.rows.iter().map(|row| row.round).collect::<Vec<_>>(),
        [1, 2, 1]
    );
    assert_eq!(first.rows[2].effort, "medium");
    assert!(first.rows[2].model_inferred);
    assert!(first.rows[2].cost().is_none());
    assert_eq!(first.rows[2].cached, None);
    assert_eq!(first.rows[2].reasoning, None);
    assert!(first.rows[1].cost().unwrap() > first.rows[0].cost().unwrap() * 1.9);
    assert!(first
        .rows
        .iter()
        .all(|row| row.duration_ms.is_none() && row.first_ms.is_none()));
    append(
        &path,
        line("event_msg", json!({"type":"task_complete","turn_id":"b"})).as_bytes(),
    );
    assert_eq!(
        reader.poll().unwrap().unwrap().sessions[0].turn_first_ms,
        None
    );
    append(
        &path,
        record("root", "a", "late-after-complete", usage(80))
            .replace(STAMP, "2026-01-01T12:00:01.000Z")
            .as_bytes(),
    );
    let after = reader.poll().unwrap().unwrap();
    assert_eq!(after.sessions[0].context_tokens, Some(272021));
    assert_eq!(after.rows[3].round, 1);
    let ui = crate::model::UiState::default();
    let totals = after.totals(&ui);
    assert_eq!(
        (totals.count, totals.input, totals.output, totals.priced),
        (4, 544083, 64, 3)
    );
    let old_round = after
        .page_rounds(&ui)
        .into_iter()
        .find(|round| round.round == 1)
        .unwrap();
    assert_eq!((old_round.totals.count, old_round.totals.output), (3, 44));
    assert_eq!(first.sessions[0].turn_first_ms, Some(0));
}

#[test]
fn context_follows_latest_turn_without_lifecycle_events() {
    let path = fixture();
    let mut file = line("session_meta", json!({"id": "root"}));
    file += &record("root", "a", "one", usage(100));
    file += &record("root", "b", "two", usage(200));
    append(&path, file.as_bytes());
    let mut reader = Reader::new(path.clone());
    assert_eq!(
        reader.poll().unwrap().unwrap().sessions[0].context_tokens,
        Some(220)
    );

    append(&path, record("root", "a", "late", usage(90)).as_bytes());
    let snapshot = reader.poll().unwrap().unwrap();
    assert_eq!(snapshot.sessions[0].context_tokens, Some(220));
    assert_eq!(snapshot.rows[2].round, 1);

    append(&path, record("root", "b", "again", usage(300)).as_bytes());
    append(
        &path,
        record("root", "b", "older-timestamp", usage(110))
            .replace(STAMP, "2026-01-01T11:59:59.000Z")
            .as_bytes(),
    );
    let snapshot = reader.poll().unwrap().unwrap();
    assert_eq!(snapshot.sessions[0].context_tokens, Some(320));
    assert_eq!(snapshot.rows[4].round, 2);
    assert_eq!(snapshot.totals(&crate::model::UiState::default()).count, 5);
}

#[test]
fn explicit_totals_do_not_fill_unknown_inputs_outputs_or_costs() {
    let path = fixture();
    let file = line("session_meta", json!({"id":"root"}))
        + &record("root", "a", "only", json!({"total_tokens":330}))
        + &record("root", "a", "normal", usage(100))
        + &record(
            "root",
            "b",
            "extra",
            json!({"input_tokens":10,"output_tokens":3,"total_tokens":15}),
        );
    append(&path, file.as_bytes());
    let mut reader = Reader::new(path);
    let snapshot = reader.poll().unwrap().unwrap();
    let totals = snapshot.totals(&crate::model::UiState::default());
    assert_eq!(snapshot.rows[0].tokens(), Some(330));
    assert_eq!(snapshot.rows[0].input, None);
    assert_eq!(snapshot.rows[0].body(), None);
    assert!(!snapshot.rows[0].flagged());
    assert_eq!(totals.tokens(), Some(465));
    assert_eq!((totals.count, totals.priced, totals.missing()), (3, 1, 2));
    assert_eq!(totals.cost(), snapshot.rows[1].cost());
    assert_eq!(totals.cache_pct(), None);
}

#[test]
fn missing_response_ids_are_distinct_even_with_the_same_timestamp() {
    let path = fixture();
    let own = record("root", "same", "", usage(100));
    let named = record("root", "same", "real", usage(100));
    let raw = line("session_meta", json!({"id":"root"})) + &own + &named + &own + &named;
    append(&path, raw.as_bytes());
    let mut reader = Reader::new(path);
    let snapshot = reader.poll().unwrap().unwrap();
    assert_eq!(snapshot.rows.len(), 3);
    assert_eq!(snapshot.rows[2].step, 3);
    assert_eq!(snapshot.rows[2].round, 1);
    assert!(snapshot.rows.iter().all(|row| row.duration_ms.is_none()));
    assert!(reader.poll().unwrap().is_none());
}

#[test]
fn late_events_cannot_reset_the_current_window_or_latest_message_speed() {
    let path = fixture();
    let mut raw = line("session_meta", json!({"id":"root"}));
    for (turn, window) in [("a", 400), ("b", 1000)] {
        raw += &line(
            "event_msg",
            json!({"type":"task_started","turn_id":turn,"model_context_window":window}),
        );
    }
    raw += &record("root", "b", "current", usage(200));
    raw += &line(
        "event_msg",
        json!({"type":"token_count","turn_id":"a","info":{"model_context_window":500}}),
    );
    raw += &line(
        "event_msg",
        json!({"type":"item_completed","turn_id":"a","item":{"type":"AgentMessage"},
            "content_token_count":90,"started_at_ms":1000,"completed_at_ms":3200}),
    );
    raw += &line(
        "event_msg",
        json!({"type":"task_started","turn_id":"a","model_context_window":300}),
    );
    raw += &line(
        "event_msg",
        json!({"type":"task_complete","turn_id":"b","time_to_first_token_ms":300}),
    );
    append(&path, raw.as_bytes());
    let mut reader = Reader::new(path);
    let snapshot = reader.poll().unwrap().unwrap();
    assert_eq!(snapshot.sessions[0].context_tokens, Some(220));
    assert_eq!(snapshot.sessions[0].context_window, Some(1000));
    assert_eq!(snapshot.sessions[0].turn_first_ms, Some(300));
    assert_eq!(snapshot.sessions[0].message_tps, None);
}

#[test]
fn legacy_and_modern_counts_do_not_double_count() {
    let path = fixture();
    let u = usage(100);
    let count = |total| {
        line(
            "event_msg",
            json!({
                "type":"token_count", "info":{"total_token_usage":{"total_tokens":total},"last_token_usage":u}
            }),
        )
    };
    let mut prefix = line("session_meta", json!({"id": "root"}));
    prefix += &line("event_msg", json!({"type":"task_started","turn_id":"a"}));
    prefix += &line(
        "turn_context",
        json!({"turn_id":"a", "model":MODEL, "effort":"persistent"}),
    );
    prefix += &count(120);
    prefix += &count(120);
    prefix += &count(240);
    append(&path, prefix.as_bytes());
    let mut reader = Reader::new(path.clone());
    let legacy = reader.poll().unwrap().unwrap();
    assert_eq!(legacy.rows.len(), 2);
    assert_eq!(legacy.rows[1].effort, "persistent");

    append(
        &path,
        line(
            "token_usage_record",
            json!({
                "thread_id":"root","turn_id":"a","response_id":"same","model":MODEL,"usage":u,
                "thread_token_usage":{"total_tokens":240}
            }),
        )
        .as_bytes(),
    );
    append(&path, record("root", "a", "next", usage(120)).as_bytes());
    append(&path, count(380).as_bytes());
    let next = reader.poll().unwrap().unwrap();
    assert_eq!(next.rows.len(), 3);
    assert_eq!(
        next.rows.iter().map(|row| row.step).collect::<Vec<_>>(),
        [1, 2, 3]
    );
    assert_eq!(next.rows[2].input, Some(120));
}

#[test]
fn truncation_rewrite_and_byte_budget_resume_without_stale_steps() {
    let path = fixture();
    let initial =
        line("session_meta", json!({"id":"a"})) + &record("a", "same", "same", usage(100));
    append(&path, initial.as_bytes());
    let mut ledger = Ledger::file(path.clone());
    let scan = ledger.poll(16).unwrap();
    assert_eq!(scan.bytes, 16);
    assert!(scan.backlog);
    assert!(ledger.rows.is_empty());
    while ledger.poll(16).unwrap().backlog {}
    assert_eq!(ledger.rows[0].session_id, "a");

    let rewrite =
        line("session_meta", json!({"id":"b"})) + &record("b", "same", "same", usage(200));
    assert_eq!(rewrite.len(), initial.len());
    fs::write(&path, rewrite).unwrap();
    assert!(ledger.poll(4096).unwrap().changed);
    assert_eq!(ledger.rows.len(), 1);
    assert_eq!(ledger.rows[0].session_id, "b");
    assert_eq!(ledger.rows[0].input, Some(200));
    fs::write(&path, []).unwrap();
    assert!(ledger.poll(4096).unwrap().changed);
    assert!(ledger.rows.is_empty());
}

#[test]
fn local_family_preserves_independent_steps_and_attach_without_host_has_no_focus() {
    let meta = |id: &str, parent: &str| {
        let path = fixture();
        let log = line("session_meta", json!({"id": id}))
            + &record(id, "same-round", "same-response", usage(100));
        append(&path, log.as_bytes());
        Meta {
            id: id.to_owned(),
            parent: parent.to_owned(),
            file: path.to_string_lossy().into_owned(),
            name: id.to_owned(),
            project: String::new(),
            status: String::new(),
        }
    };
    let parent = meta("parent", "");
    let child = meta("child", "parent");
    let other = meta("other", "");
    let home = PathBuf::from(&parent.file)
        .parent()
        .unwrap()
        .join("synthetic-home");
    let mut reader = Reader::local(home.clone(), home);
    let Source::Local(local) = &mut reader.source else {
        unreachable!();
    };
    local.catalog_at = Some(Instant::now());
    local.timing_path = None;
    local.catalog = vec![parent, child, other];
    for meta in &local.catalog {
        local.ledgers.insert(meta.id.clone(), Ledger::catalog(meta));
    }
    assert_eq!(
        timing_scope(Some("parent"), &local.catalog),
        HashSet::from(["parent", "child"])
    );

    let first = reader.poll().unwrap().unwrap();
    assert_eq!(first.active_session.as_deref(), Some("parent"));
    assert_eq!(first.sessions.len(), 3);
    assert_eq!(first.rows.len(), 3);
    let mut ui = crate::model::UiState::default();
    assert_eq!(first.scope(&ui).len(), 2);
    assert!(first
        .scope(&ui)
        .iter()
        .all(|row| row.step == 1 && row.round == 1));
    ui.session = Some("other".to_owned());
    reader.set_selection(ui.session.clone());
    let selected = reader.poll().unwrap().unwrap();
    assert_eq!(selected.active_session.as_deref(), Some("parent"));
    assert_eq!(selected.scope(&ui).len(), 1);
    reader.set_selection(None);
    reader.set_process(0);
    assert_eq!(reader.poll().unwrap().unwrap().active_session, None);
    reader.set_standalone();
    assert_eq!(
        reader.poll().unwrap().unwrap().active_session.as_deref(),
        Some("parent")
    );
}
