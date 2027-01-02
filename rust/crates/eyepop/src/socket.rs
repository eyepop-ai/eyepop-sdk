use std::collections::HashMap;
use std::mem;
use std::sync::Arc;
use std::time::Duration;

use futures_util::{Sink, SinkExt, Stream, StreamExt};
use serde::Serialize;
use tokio::sync::mpsc::{self, OwnedPermit};
use tokio::time::{self, Instant, Interval, MissedTickBehavior};
use tokio_tungstenite::tungstenite::handshake::client::Request;
use tokio_tungstenite::tungstenite::{self, Message as Frame};

use crate::http::BoxFuture;
use crate::protocol::{Command, Message};
use crate::server_message::{ServerMessage, server_message_of, source_id_of};
use crate::{Error, ErrorCode};

const HEARTBEAT_INTERVAL: Duration = Duration::from_secs(20);
const ANSWERS_WAITING_TO_BE_READ: usize = 16;

pub(crate) trait WebSocket:
    Stream<Item = tungstenite::Result<Frame>> + Sink<Frame, Error = tungstenite::Error> + Send + Unpin
{
}

impl<Transport> WebSocket for Transport where
    Transport: Stream<Item = tungstenite::Result<Frame>>
        + Sink<Frame, Error = tungstenite::Error>
        + Send
        + Unpin
{
}

pub(crate) type OpenWebSocket =
    Arc<dyn Fn(Request) -> BoxFuture<tungstenite::Result<Box<dyn WebSocket>>> + Send + Sync>;

pub(crate) type Answers = mpsc::Receiver<Result<ServerMessage, Error>>;

type Answering = mpsc::Sender<Result<ServerMessage, Error>>;

enum Outgoing {
    Ask {
        id: String,
        frame: Frame,
        answering: Answering,
    },
    Send(Frame),
}

/// A handle to the task that owns a socket. The socket says `quit` and closes once every handle
/// is dropped.
#[derive(Clone)]
pub(crate) struct Socket {
    outgoing: mpsc::Sender<Outgoing>,
}

impl Socket {
    pub(crate) fn over(
        web_socket: Box<dyn WebSocket>,
        on_credential_expired: impl FnOnce() + Send + 'static,
    ) -> Self {
        let (outgoing, queued) = mpsc::channel(4);
        let first_beat = Instant::now() + HEARTBEAT_INTERVAL;
        let mut beats = time::interval_at(first_beat, HEARTBEAT_INTERVAL);
        // Beats missed while the runtime was busy must not come at once and read as silence.
        beats.set_missed_tick_behavior(MissedTickBehavior::Delay);
        let task = SocketTask {
            web_socket,
            asked: HashMap::new(),
            undelivered: None,
            heard_since_last_beat: true,
            on_credential_expired: Some(Box::new(on_credential_expired)),
        };
        tokio::spawn(task.run(queued, beats));
        Self { outgoing }
    }

    /// Sends a command and gives every message that comes back under its id.
    pub(crate) async fn ask(&self, id: &str, command: &impl Serialize) -> Result<Answers, Error> {
        let frame = frame_of(command)?;
        let (answering, answers) = mpsc::channel(ANSWERS_WAITING_TO_BE_READ);
        let ask = Outgoing::Ask {
            id: id.to_owned(),
            frame,
            answering,
        };
        self.queue(ask).await?;
        Ok(answers)
    }

    pub(crate) async fn send(&self, command: &impl Serialize) -> Result<(), Error> {
        let frame = frame_of(command)?;
        self.queue(Outgoing::Send(frame)).await
    }

    async fn queue(&self, outgoing: Outgoing) -> Result<(), Error> {
        let queued = self.outgoing.send(outgoing).await;
        queued.map_err(|_| Error::own(ErrorCode::ConnectionFailed))
    }
}

fn frame_of(command: &impl Serialize) -> Result<Frame, Error> {
    let command_json = serde_json::to_string(command)
        .map_err(|cause| Error::own(ErrorCode::InvalidRequest).caused_by(cause))?;
    Ok(Frame::text(command_json))
}

struct SocketTask {
    web_socket: Box<dyn WebSocket>,
    asked: HashMap<String, Answering>,
    /// A message its reader has no room for yet. Nothing more is received until it is delivered,
    /// so a slow reader makes the server wait.
    undelivered: Option<(Answering, ServerMessage)>,
    heard_since_last_beat: bool,
    on_credential_expired: Option<Box<dyn FnOnce() + Send>>,
}

impl SocketTask {
    async fn run(mut self, mut queued: mpsc::Receiver<Outgoing>, mut beats: Interval) {
        let failure = loop {
            let has_undelivered = self.undelivered.is_some();
            let step = tokio::select! {
                outgoing = queued.recv() => match outgoing {
                    Some(outgoing) => self.send_out(outgoing).await,
                    None => return self.quit().await,
                },
                frame = self.web_socket.next(), if !has_undelivered => self.receive(frame),
                permit = room_for(&self.undelivered), if has_undelivered => {
                    self.deliver(permit);
                    Ok(())
                }
                _ = beats.tick() => self.beat().await,
            };
            if let Err(failure) = step {
                break failure;
            }
        };
        self.fail(failure).await;
    }

    async fn send_out(&mut self, outgoing: Outgoing) -> Result<(), Error> {
        match outgoing {
            Outgoing::Ask {
                id,
                frame,
                answering,
            } => {
                self.asked.insert(id, answering);
                self.send_frame(frame).await
            }
            Outgoing::Send(frame) => self.send_frame(frame).await,
        }
    }

    async fn send_frame(&mut self, frame: Frame) -> Result<(), Error> {
        let sending = self.web_socket.send(frame);
        match time::timeout(HEARTBEAT_INTERVAL, sending).await {
            Ok(sent) => sent.map_err(lost),
            Err(_) => Err(Error::own(ErrorCode::ConnectionFailed)),
        }
    }

    fn receive(&mut self, frame: Option<tungstenite::Result<Frame>>) -> Result<(), Error> {
        let frame = match frame {
            Some(frame) => frame.map_err(lost)?,
            None => return Err(Error::own(ErrorCode::ConnectionFailed)),
        };
        self.heard_since_last_beat = true;
        match frame {
            Frame::Text(text) => self.route(&text),
            Frame::Binary(_) => Err(Error::own(ErrorCode::UnexpectedAnswer)),
            Frame::Close(close) => {
                let reason = close.map(|close| close.reason.to_string());
                Err(self.closed(reason.unwrap_or_default()))
            }
            Frame::Ping(_) | Frame::Pong(_) | Frame::Frame(_) => Ok(()),
        }
    }

    fn route(&mut self, text: &str) -> Result<(), Error> {
        let Some(received) = server_message_of(text)? else {
            return Ok(());
        };
        let id = source_id_of(&received.message);
        if let (None, Message::Error { error, message, .. }) = (id, &received.message) {
            return Err(server_error(error, message.as_deref()));
        }
        let is_last = matches!(
            received.message,
            Message::End { .. } | Message::Error { .. }
        );
        let answering = match id {
            Some(id) if is_last => self.asked.remove(id),
            Some(id) => self.asked.get(id).cloned(),
            None => None,
        };
        self.undelivered = answering.map(|answering| (answering, received));
        Ok(())
    }

    fn deliver(&mut self, permit: Option<OwnedPermit<Result<ServerMessage, Error>>>) {
        let undelivered = mem::take(&mut self.undelivered);
        if let (Some((_, received)), Some(permit)) = (undelivered, permit) {
            permit.send(Ok(received));
        }
        // The server could not be heard while the reader was full.
        self.heard_since_last_beat = true;
    }

    async fn beat(&mut self) -> Result<(), Error> {
        let heard = mem::replace(&mut self.heard_since_last_beat, false);
        if !heard && self.undelivered.is_none() {
            return Err(Error::own(ErrorCode::ConnectionFailed));
        }
        let ping = Command::Ping {
            id: "ping".to_owned(),
        };
        let frame = frame_of(&ping)?;
        self.send_frame(frame).await
    }

    fn closed(&mut self, reason: String) -> Error {
        if reason == "credential_expired"
            && let Some(refuse_the_token) = self.on_credential_expired.take()
        {
            refuse_the_token();
        }
        if reason.is_empty() {
            return Error::own(ErrorCode::ConnectionFailed);
        }
        Error::new(ErrorCode::ConnectionFailed, reason)
    }

    async fn fail(mut self, failure: Error) {
        if let Some((answering, received)) = self.undelivered.take() {
            // A reader that is gone wants neither the message nor the failure.
            let _ = answering.send(Ok(received)).await;
        }
        for (_, answering) in self.asked.drain() {
            let _ = answering.send(Err(failure.clone())).await;
        }
        // The socket has failed already, so how its close goes changes nothing.
        let _ = time::timeout(HEARTBEAT_INTERVAL, self.web_socket.close()).await;
    }

    async fn quit(mut self) {
        let quit = Command::Quit {
            id: "quit".to_owned(),
        };
        let Ok(frame) = frame_of(&quit) else {
            return;
        };
        if self.send_frame(frame).await.is_err() {
            return;
        }
        let closing = async {
            if self.web_socket.close().await.is_err() {
                return;
            }
            while let Some(Ok(frame)) = self.web_socket.next().await {
                if let Frame::Close(Some(close)) = frame {
                    let reason = close.reason.to_string();
                    self.closed(reason);
                }
            }
        };
        // A server that never answers the close is left behind.
        let _ = time::timeout(HEARTBEAT_INTERVAL, closing).await;
    }
}

async fn room_for(
    undelivered: &Option<(Answering, ServerMessage)>,
) -> Option<OwnedPermit<Result<ServerMessage, Error>>> {
    let (answering, _) = undelivered.as_ref()?;
    let answering = answering.clone();
    answering.reserve_owned().await.ok()
}

pub(crate) fn server_error(code: &str, message: Option<&str>) -> Error {
    let code = ErrorCode::from(code);
    match message.filter(|words| !words.is_empty()) {
        Some(words) => Error::new(code, words.to_owned()),
        None => Error::own(code),
    }
}

fn lost(cause: tungstenite::Error) -> Error {
    Error::own(ErrorCode::ConnectionFailed).caused_by(cause)
}
