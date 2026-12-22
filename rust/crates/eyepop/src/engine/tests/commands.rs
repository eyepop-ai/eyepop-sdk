use super::session::{HOUR, Session, closed, dropped, live, of, only, url};
use crate::engine::error::ErrorKind;
use crate::engine::io::{Input, Outcome, Output, Report};
use crate::engine::source::{Media, Member, Source, SourceOptions};
use crate::engine::state::{Origin, Phase};
use crate::engine::timers::TimerKind;
use crate::protocol::{Camera, ComponentParams, GetGraphFormat, Roi};
use serde_json::json;

#[test]
fn a_source_without_options_sends_only_its_id_and_media() {
    let mut session = Session::opened();

    let id = session.set_source(url());

    let want = json!({"type": "setSource", "id": id, "url": "https://example.com/a.jpg"});
    assert_eq!(session.sent(), [want]);
}

#[test]
fn the_options_reach_the_wire_and_no_mode_is_sent() {
    let mut session = Session::opened();
    let params = json!({"componentId": 1, "values": {"prompt": "x"}});
    let roi = json!({"type": "rectangle", "x": 0, "y": 0, "width": 1, "height": 1});
    let options = SourceOptions {
        params: Some(vec![ComponentParams::from_json(&params).unwrap()]),
        roi: Some(Roi::from_json(&roi).unwrap()),
        camera: Some(Camera::from_json(&json!({"hfovDegrees": 90})).unwrap()),
        fps: Some("5/1".to_string()),
        live: true,
        preempt: false,
    };

    let id = session.set_source(Source {
        media: Media::Asset("uuid-1".to_string()),
        options,
    });

    let want = json!({
        "type": "setSource", "id": id, "assetUuid": "uuid-1", "params": [params], "roi": roi,
        "camera": {"hfovDegrees": 90}, "fps": "5/1", "live": true,
    });
    assert_eq!(session.sent(), [want]);
}

#[test]
fn a_graph_command_completes_with_the_answer_of_the_server() {
    let mut session = Session::opened();
    session.feed(Input::GetGraph {
        format: GetGraphFormat::Dot,
        verbose: Some(true),
    });
    let id = session.issued();
    assert_eq!(
        session.sent(),
        [json!({"type": "getGraph", "id": id, "format": "dot", "verbose": true})]
    );

    let answer = json!({"type": "result", "id": id, "graph": "digraph {}"});
    session.hear(answer.clone());

    let completed = Output::Completed {
        command_id: id,
        answer,
    };
    assert_eq!(session.out, [completed]);
}

#[test]
fn a_message_that_concerns_nothing_open_changes_nothing() {
    let mut session = Session::opened();
    session.ping();
    session.set_source(live(url()));
    let before = session.state.clone();

    for message in [
        json!({"type": "dropped", "id": "999", "count": 1}),
        json!({"type": "end", "id": "999", "reason": "eos"}),
        json!({"type": "result", "id": "999"}),
        json!({"type": "pong", "id": "999"}),
        json!({"type": "send", "id": "999", "credit": 1000}),
        json!({"type": "credit", "id": "999", "bytes": 1000}),
        json!({"type": "done"}),
        json!({"type": "from-the-future"}),
    ] {
        session.hear(message);

        assert_eq!(session.out, []);
        assert_eq!(session.state, before);
    }
}

#[test]
fn an_error_with_no_id_is_the_last_error_with_the_servers_words_and_reaches_no_run_or_command() {
    let mut session = Session::opened();
    session.set_source(url());
    session.ping();

    session.hear(json!({"type": "error", "error": "internal", "message": "a group is never live"}));

    assert_eq!(session.out, []);
    let error = session.last_error();
    assert_eq!(
        (error.kind, error.error_code.as_deref()),
        (ErrorKind::CommandRejected, Some("internal"))
    );
    assert!(error.message.contains("a group is never live"));
}

#[test]
fn a_message_that_arrives_after_its_socket_failed_is_dropped() {
    let mut session = Session::opened();
    let id = session.set_source(url());
    session.fail(dropped());

    session.hear(json!({"type": "dropped", "id": id, "count": 1}));

    assert_eq!(session.out, []);
}

#[test]
fn the_result_of_the_set_pop_a_reconnect_sent_completes_no_command() {
    let mut session = Session::opened();
    let pop = session.state.pop.clone();
    session.fail(dropped());
    session.open();
    let id = only(session.sent())["id"].clone();

    session.hear(json!({"type": "result", "id": id}));

    assert_eq!(session.out, []);
    assert_eq!(session.state.pop, pop);
    assert_eq!(session.state.pending, []);
}

#[test]
fn a_second_reconnect_does_not_send_the_set_pop_of_the_first_again() {
    let mut session = Session::opened();
    session.fail(dropped());
    session.open();
    session.fail(dropped());

    session.open();

    assert_eq!(only(session.sent())["type"], "setPop");
}

#[test]
fn a_set_pop_still_pending_when_the_socket_drops_is_sent_after_the_pop_that_applied() {
    let mut session = Session::opened();
    let pending = session.set_pop();
    session.fail(dropped());

    session.open();

    let sent = session.sent();
    assert_eq!(sent.len(), 2);
    assert_eq!(sent[0]["pop"], json!({"components": []}));
    assert_eq!(sent[1]["id"], json!(pending));
}

#[test]
fn an_open_of_a_socket_that_is_open_already_changes_nothing() {
    let mut session = Session::opened();
    let before = session.state.clone();

    session.report(Report::Opened);

    assert_eq!(session.out, []);
    assert_eq!(session.state, before);
}

#[test]
fn a_refused_set_pop_blocks_no_other_command_while_a_pop_is_held() {
    let mut session = Session::opened();
    let refused = session.set_pop();
    session.refuse(&refused, "pop_invalid");

    session.ping();

    assert_eq!(only(session.sent())["type"], "ping");
}

#[test]
fn a_source_set_after_the_first_pop_was_refused_ends_with_that_error() {
    let mut session = Session::new();
    let refused = session.set_pop();
    session.open();
    session.refuse(&refused, "pop_invalid");

    let id = session.set_source(url());

    let (run_id, outcome) = only(session.closed_runs());
    assert_eq!(run_id, id);
    assert!(
        matches!(outcome, Outcome::Failed(error) if error.error_code.as_deref() == Some("pop_invalid"))
    );
    assert_eq!(session.state.sources, []);
}

#[test]
fn a_refused_ping_while_no_pop_is_held_does_not_block_the_commands_after_it() {
    let mut session = Session::new();
    let refused = session.ping();
    session.exchanged(HOUR);
    session.open();
    session.refuse(&refused, "unsupported");

    session.ping();

    assert_eq!(only(session.sent())["type"], "ping");
    assert_eq!(session.failed_commands(), []);
}

#[test]
fn a_pipeline_stopped_while_a_set_pop_is_pending_leaves_a_ping_pending_with_it() {
    let mut session = Session::opened();
    let ping = session.ping();
    let set_pop = session.set_pop();

    session.fail(closed(1011, Some("pipeline_stopped")));

    assert_eq!(only(session.failed_commands()).0, set_pop);
    assert_eq!(only(&session.state.pending).id, ping);
}

#[test]
fn quit_does_not_report_the_set_pop_a_reconnect_sent() {
    let mut session = Session::opened();
    session.fail(dropped());
    session.open();
    assert_eq!(only(&session.state.pending).origin, Origin::Reconnect);
    let ping = session.ping();

    session.feed(Input::Quit);

    assert_eq!(only(session.failed_commands()).0, ping);
}

#[test]
fn a_source_sent_again_after_a_delay_gets_its_messages() {
    let mut session = Session::opened();
    let id = session.set_source(url());
    session.refuse(&id, "overloaded");
    session.elapse(&TimerKind::Resend(id.clone()));

    session.hear(json!({"type": "dropped", "id": id, "count": 3}));

    assert!(matches!(only(&session.out), Output::Deliver { run_id, .. } if *run_id == id));
}

#[test]
fn cancelling_an_id_that_is_not_open_changes_nothing() {
    let mut session = Session::opened();
    session.set_source(live(url()));
    let before = session.state.clone();

    session.cancel("no-such-id");

    assert_eq!(session.out, []);
    assert_eq!(session.state, before);
}

#[test]
fn a_command_while_backing_off_waits_and_asks_for_no_second_connect() {
    let mut session = Session::opened();
    session.fail(dropped());

    let id = session.ping();

    assert_eq!(session.out, [Output::Issued(id)]);
    assert_eq!(session.state.phase, Phase::BackingOff);
}

#[test]
fn a_group_keeps_its_id_and_media_when_it_is_sent_again() {
    let mut session = Session::opened();
    let id = session.set_source(of(Media::Group(vec![Member::Url(
        "https://example.com/b.jpg".to_string(),
    )])));
    let first = session.sent();
    session.fail(dropped());

    session.open();

    let again: Vec<_> = session
        .sent()
        .into_iter()
        .filter(|command| command["id"] == json!(id))
        .collect();
    assert_eq!(again, first);
}
