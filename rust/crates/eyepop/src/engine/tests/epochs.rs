use super::session::{Session, received, stream, stream_error, upgrade, upload_source, url};
use crate::engine::frame_codec::Malformed;
use crate::engine::io::{Input, Report, StreamPosition};
use crate::engine::supervision::Failure;
use serde_json::json;

/// Each report must do something in its own epoch, so that only the epoch can be what drops it in another.
fn assert_only_the_current_epoch_is_heard(session: &Session, reports: &[Report]) {
    let current = session.state.epoch;
    for report in reports {
        for epoch in [current - 1, current, current + 1] {
            let mut session = session.clone();
            let before = session.state.clone();
            session.feed(Input::Reported {
                epoch,
                report: report.clone(),
            });
            let ignored = session.state == before && session.out.is_empty();
            assert_eq!(
                ignored,
                epoch != current,
                "{report:?} in epoch {epoch} of {current}"
            );
        }
    }
}

#[test]
fn an_open_socket_drops_what_another_epoch_reports() {
    let mut session = Session::opened();
    let run = session.set_source(url());
    let upload = session.set_source(upload_source(stream(None)));
    session.hear(json!({"type": "send", "id": upload, "credit": 100}));
    let token = session.reads()[0].token;

    assert_only_the_current_epoch_is_heard(
        &session,
        &[
            Report::Reading,
            received(json!({"type": "dropped", "id": run, "count": 1})),
            Report::Malformed(Malformed("not JSON".to_string())),
            Report::Failed(Failure::Silent),
            Report::UploadRead {
                token,
                data: vec![0; 10],
                stream: StreamPosition::MoreToRead,
            },
            Report::UploadFailed {
                token,
                cause: stream_error(),
            },
        ],
    );
}

#[test]
fn a_connecting_pipeline_drops_what_another_epoch_reports() {
    let mut session = Session::new();
    session.ping();
    let expires_at = session.now();

    assert_only_the_current_epoch_is_heard(
        &session,
        &[
            Report::Opened,
            Report::Exchanged { expires_at },
            Report::Failed(upgrade(None)),
        ],
    );
}
