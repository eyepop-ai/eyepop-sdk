use std::time::Duration;

use tokio::runtime::Handle;
use tokio::time::Instant;

use crate::protocol::{Command, EndMessageReason, Message};
use crate::retry::try_until;
use crate::server_message::ServerMessage;
use crate::socket::{Answers, Socket, server_error};
use crate::{Error, ErrorCode};

/// A source EyePop has not ended. Dropping it stops it.
pub(crate) struct OpenSource {
    pub(crate) socket: Socket,
    pub(crate) id: String,
    answers: Answers,
    runtime: Handle,
    has_ended: bool,
}

impl OpenSource {
    pub(crate) fn new(socket: Socket, id: impl Into<String>, answers: Answers) -> Self {
        Self {
            socket,
            id: id.into(),
            answers,
            runtime: Handle::current(),
            has_ended: false,
        }
    }

    pub(crate) async fn next(&mut self) -> Result<ServerMessage, Error> {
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
            id: self.id.clone(),
        };
        // A socket that is already lost has no source left to stop.
        self.runtime
            .spawn(async move { socket.send(&stop_source).await });
    }
}

/// What is left of a try. Only waits for EyePop use it up: a run also waits for the app to take
/// its events, for as long as the app likes.
pub(crate) struct TryTime(pub(crate) Duration);

impl TryTime {
    /// Takes the time from the try without cutting the wait off, for what limits itself.
    pub(crate) async fn count<Answer>(&mut self, eyepop: impl Future<Output = Answer>) -> Answer {
        let waiting_since = Instant::now();
        let answer = eyepop.await;
        self.0 = self.0.saturating_sub(waiting_since.elapsed());
        answer
    }

    pub(crate) async fn wait_for<Answer>(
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

pub(crate) async fn next_answer(answers: &mut Answers) -> Result<ServerMessage, Error> {
    let lost = || Err(Error::own(ErrorCode::ConnectionFailed));
    answers.recv().await.unwrap_or_else(lost)
}

pub(crate) fn failure_in(message: &Message) -> Option<Error> {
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
