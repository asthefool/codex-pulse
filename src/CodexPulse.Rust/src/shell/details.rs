use super::{Snapshot, UiState};

#[derive(Default)]
pub(super) struct Details {
    pub open: bool,
    pub paused: bool,
}

impl Details {
    pub fn visible(&self) -> bool {
        self.open && !self.paused
    }

    /// 返回是否切换了宿主聊天。手选的历史会话只决定阅读内容，不代表宿主聊天。
    pub fn update(
        &mut self,
        following: bool,
        ui: &mut UiState,
        current: &mut Snapshot,
        next: Snapshot,
    ) -> bool {
        let previous = current.active_session.as_deref();
        let incoming = next.active_session.as_deref();
        // 切出、改订阅或日志暂时空白时，旧快照只用于恢复阅读位置，不再显示。
        self.paused = following && previous.is_some() && incoming.is_none();
        if self.paused {
            return false;
        }
        let switched = following && previous.is_some() && previous != incoming;
        if switched {
            self.open = false;
            *ui = UiState {
                dark: ui.dark,
                usage_days: ui.usage_days,
                usage_group: ui.usage_group,
                ..Default::default()
            };
            *current = next;
            ui.refresh(current);
        } else {
            ui.replace_snapshot(current, next);
        }
        switched
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::model::{Action, Row, Session, Tab};

    fn sample(active: &str) -> Snapshot {
        let mut snapshot = Snapshot {
            active_session: Some(active.into()),
            ..Default::default()
        };
        for id in ["a", "b", "history"] {
            snapshot.sessions.push(Session {
                id: id.into(),
                ..Default::default()
            });
            snapshot.rows.extend((1..=75).map(|step| Row {
                session_id: id.into(),
                step,
                timestamp_ms: step as i64,
                ..Default::default()
            }));
        }
        snapshot
    }

    fn reading() -> (Details, UiState, Snapshot) {
        let data = sample("a");
        let mut ui = UiState::default();
        ui.refresh(&data);
        ui.apply(Action::SelectSession(Some("history".into())), &data);
        ui.apply(Action::Page(1), &data);
        ui.apply(Action::Scroll(5), &data);
        let key = data.scope(&ui)[ui.page_start() + 5].key();
        ui.apply(Action::SelectRow(key), &data);
        (
            Details {
                open: true,
                paused: false,
            },
            ui,
            data,
        )
    }

    #[test]
    fn same_chat_resumes_history_after_missing_host_and_unknown_route() {
        let (mut details, mut ui, mut data) = reading();
        let selected = ui.selected.clone();
        let mut waiting = sample("b");
        waiting.active_session = None;
        for blank in [Snapshot::default(), waiting] {
            assert!(!details.update(true, &mut ui, &mut data, blank));
            assert!(!details.visible());
        }
        assert!(!details.update(true, &mut ui, &mut data, sample("a")));
        assert!(details.visible());
        assert_eq!(ui.session.as_deref(), Some("history"));
        assert_eq!((ui.page, ui.scroll), (1, 5));
        assert_eq!(ui.selected, selected);
    }

    #[test]
    fn different_chat_collapses_and_clears_old_history_even_after_unknown_route() {
        for interrupted in [false, true] {
            let (mut details, mut ui, mut data) = reading();
            ui.dark = true;
            ui.tab = Tab::Sessions;
            ui.effort = Some("high".into());
            if interrupted {
                details.update(true, &mut ui, &mut data, Snapshot::default());
            }
            assert!(details.update(true, &mut ui, &mut data, sample("b")));
            assert!(!details.open && !details.paused);
            assert!(ui.dark && ui.effort.is_none() && ui.session.is_none());
            assert_eq!((ui.tab, ui.page, ui.scroll), (Tab::Calls, 0, 0));
            assert!(ui.selected.is_none());
            assert_eq!(ui.anchor.as_ref().unwrap().session_id, "b");
        }
    }

    #[test]
    fn standalone_catalog_reordering_does_not_override_manual_selection() {
        let (mut details, mut ui, mut data) = reading();
        assert!(!details.update(false, &mut ui, &mut data, sample("b")));
        assert!(details.visible());
        assert_eq!(ui.session.as_deref(), Some("history"));
        assert_eq!((ui.page, ui.scroll), (1, 5));
    }
}
