use std::time::Duration;

use serde_json::json;
use tokio::runtime::Handle;
use tokio::time::Instant;

use crate::client::Service;
use crate::playback::{Playback, end_of, on_drop, on_message};
use crate::protocol::{Command, EndMessageReason, Message};
use crate::retry::{Tries, try_until};
use crate::run_event::Report;
use crate::server_message::ServerMessage;
use crate::socket::{Answers, Socket, server_error};
use crate::{Client, Error, ErrorCode, Media, PopInput, RunEvent, Source};

const SOURCE_ID: &str = "source-1";
const POP_ID: &str = "pop";

/// A source EyePop has not ended. Dropping it stops it.
struct OpenSource {
    socket: Socket,
    answers: Answers,
    runtime: Handle,
    has_ended: bool,
}

impl OpenSource {
    async fn next(&mut self) -> Result<ServerMessage, Error> {
        let received = next_answer(&mut self.answers).await;
        if let Ok(ServerMessage {
            message: Message::End { .. } | Message::Error { .. },
            ..
        })
        | Err(_) = &received
        {
            self.has_ended = true;
        }
        received
    }
}

impl Drop for OpenSource {
    fn drop(&mut self) {
        if self.has_ended {
            return;
        }
        let socket = self.socket.clone();
        let stop_source = Command::StopSource {
            id: SOURCE_ID.to_owned(),
        };
        // A socket that is already lost has no source left to stop.
        self.runtime
            .spawn(async move { socket.send(&stop_source).await });
    }
}

/// What is left of a try. Only waits for EyePop use it up: a run also waits for the app to take
/// its events, for as long as the app likes.
struct TryTime(Duration);

impl TryTime {
    async fn wait_for<Answer>(
        &mut self,
        eyepop: impl Future<Output = Result<Answer, Error>>,
    ) -> Result<Answer, Error> {
        let waiting_since = Instant::now();
        let try_ends_at = waiting_since + self.0;
        let answer = try_until(try_ends_at, eyepop).await;
        self.0 = self.0.saturating_sub(waiting_since.elapsed());
        answer
    }
}

async fn next_answer(answers: &mut Answers) -> Result<ServerMessage, Error> {
    let lost = || Err(Error::own(ErrorCode::ConnectionFailed));
    answers.recv().await.unwrap_or_else(lost)
}

pub(crate) async fn play_media(
    client: Client,
    pop: PopInput,
    media: Media,
    report: Report,
) -> Result<(), Error> {
    if media.is_path() {
        let message = "This version of the SDK does not read local files.".to_owned();
        return Err(Error::new(ErrorCode::PathUnsupported, message));
    }
    let Service {
        settings, random, ..
    } = client.service()?;
    let is_livestream = media.is_livestream();
    let deadline = if is_livestream {
        Duration::MAX
    } else {
        settings.timeout
    };
    let mut tries = Tries::within(deadline);
    let source = Source::Media(Box::new(media.clone()));
    let mut media_run = MediaRun {
        client: &client,
        pop,
        media,
        source,
        report,
        playback: Playback::new(),
    };
    loop {
        let failure = match media_run.start(settings.try_timeout).await {
            Ok(started) => match media_run.play_to_end(started).await {
                // A new connection plays a video from the start, so its predictions would come twice.
                Err(failure) if is_livestream => failure,
                outcome => return outcome,
            },
            Err(failure) => failure,
        };
        let report = &media_run.report;
        tries.wait_after(failure, random, Some(report)).await?;
    }
}

struct MediaRun<'a> {
    client: &'a Client,
    pop: PopInput,
    media: Media,
    source: Source,
    report: Report,
    playback: Playback,
}

#[derive(PartialEq)]
enum Progress {
    Starting,
    Playing,
    Ended,
}

struct Started {
    open_source: OpenSource,
    progress: Progress,
}

impl MediaRun<'_> {
    /// One try, from opening a socket until EyePop plays the source.
    async fn start(&mut self, try_timeout: Duration) -> Result<Started, Error> {
        let playback_so_far = self.playback.clone();
        self.playback = on_drop(playback_so_far);
        let mut try_time = TryTime(try_timeout);
        let setting_the_source = self.set_source();
        let mut open_source = try_time.wait_for(setting_the_source).await?;
        loop {
            let next_message = open_source.next();
            let received = try_time.wait_for(next_message).await?;
            let progress = self.tell(received).await?;
            if progress != Progress::Starting {
                return Ok(Started {
                    open_source,
                    progress,
                });
            }
        }
    }

    async fn set_source(&self) -> Result<OpenSource, Error> {
        let socket = self.client.open_socket().await?;
        let set_pop = json!({ "type": "setPop", "id": POP_ID, "pop": self.pop });
        let mut pop_answers = socket.ask(POP_ID, &set_pop).await?;
        let pop_answer = next_answer(&mut pop_answers).await?;
        if let Some(refusal) = failure_in(&pop_answer.message) {
            return Err(refusal);
        }
        let set_source = self.media.set_source(SOURCE_ID);
        let answers = socket.ask(SOURCE_ID, &set_source).await?;
        Ok(OpenSource {
            socket,
            answers,
            runtime: Handle::current(),
            has_ended: false,
        })
    }

    async fn play_to_end(&mut self, started: Started) -> Result<(), Error> {
        let Started {
            mut open_source,
            mut progress,
        } = started;
        while progress != Progress::Ended {
            let received = open_source.next().await?;
            progress = self.tell(received).await?;
        }
        // The socket closes now, however long the app takes to read the end.
        drop(open_source);
        let run_end = end_of(&self.playback);
        let _ = self.report.send(RunEvent::End(run_end)).await;
        Ok(())
    }

    /// Reports what a message of the source says.
    async fn tell(&mut self, received: ServerMessage) -> Result<Progress, Error> {
        if let Some(failure) = failure_in(&received.message) {
            return Err(failure);
        }
        let progress = match received.message {
            Message::Start { .. } => Progress::Playing,
            Message::End { .. } => Progress::Ended,
            _ => Progress::Starting,
        };
        let playback = self.playback.clone();
        let step = on_message(playback, received, &self.source);
        self.playback = step.playback;
        if let Some(event) = step.event {
            let _ = self.report.send(event).await;
        }
        Ok(progress)
    }
}

fn failure_in(message: &Message) -> Option<Error> {
    match message {
        Message::Error { error, message, .. } => Some(server_error(error, message.as_deref())),
        Message::End {
            reason: EndMessageReason::Error,
            message,
            ..
        } => {
            let code = ErrorCode::SourceFailed;
            let failure = match message {
                Some(message) => Error::new(code, message.clone()),
                None => Error::own(code),
            };
            Some(failure)
        }
        _ => None,
    }
}
