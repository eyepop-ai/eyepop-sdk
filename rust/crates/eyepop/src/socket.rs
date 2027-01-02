use std::collections::{HashMap, VecDeque};
use std::future::ready;
use std::mem;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, OnceLock};
use std::time::Duration;

use bytes::Bytes;
use futures_util::{FutureExt, Sink, SinkExt, Stream, StreamExt};
use serde::Serialize;
use tokio::sync::mpsc::{self, OwnedPermit};
use tokio::sync::oneshot;
use tokio::time::{self, Instant, Interval, MissedTickBehavior};
use tokio_tungstenite::tungstenite::protocol::frame::Frame as Fragment;
use tokio_tungstenite::tungstenite::protocol::frame::coding::{Data, OpCode};
use tokio_tungstenite::tungstenite::{self, Message as Frame};

use crate::protocol::{Command, Message};
use crate::server_message::{ServerMessage, server_message_of, source_id_of};
use crate::upload::UploadEvent;
use crate::{Error, ErrorCode};

const HEARTBEAT_INTERVAL: Duration = Duration::from_secs(20);
const ANSWERS_WAITING_TO_BE_READ: usize = 16;
const CHUNK_OF_UPLOAD: u8 = 1;
const COMBINED_UPLOAD: u8 = 2;
const FRAGMENT_BYTES: usize = 64 * 1024;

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

pub(crate) type Answers = mpsc::Receiver<Result<ServerMessage, Error>>;

type Answering = mpsc::Sender<Result<ServerMessage, Error>>;

/// Ready once a message is written to the socket, or the socket is lost.
pub(crate) type Written = oneshot::Receiver<()>;

pub(crate) type UploadEvents = mpsc::UnboundedReceiver<UploadEvent>;

/// Where what the server says about an upload goes, which is past the reader of the answers.
type UploadEventSender = mpsc::UnboundedSender<UploadEvent>;

type Listener = Box<dyn Fn(&Message) + Send + Sync>;

enum Outgoing {
    Ask {
        id: String,
        frame: Frame,
        answering: Answering,
        upload_event_sender: Option<UploadEventSender>,
        written: Option<oneshot::Sender<()>>,
    },
    Send(Frame),
    SendChunk(Frame),
}

/// A handle to the task that owns a socket. The socket says `quit` and closes once every handle
/// is dropped.
#[derive(Clone)]
pub(crate) struct Socket {
    outgoing: mpsc::Sender<Outgoing>,
    has_carried_a_source: Arc<AtomicBool>,
    listener: Arc<OnceLock<Listener>>,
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
        let listener = Arc::<OnceLock<Listener>>::default();
        let task = SocketTask {
            web_socket,
            listener: listener.clone(),
            asked: HashMap::new(),
            upload_event_senders: HashMap::new(),
            unsent_fragments: VecDeque::new(),
            fragments_written: None,
            undelivered: None,
            heard_since_last_beat: true,
            chunk_left_since_last_beat: false,
            on_credential_expired: Some(Box::new(on_credential_expired)),
        };
        tokio::spawn(task.run(queued, beats));
        Self {
            outgoing,
            has_carried_a_source: Arc::default(),
            listener,
        }
    }

    /// The listener hears each source's message as it is received, before its reader has it. Only
    /// the first listener of a socket is kept.
    pub(crate) fn on_received(&self, listener: impl Fn(&Message) + Send + Sync + 'static) {
        let _ = self.listener.set(Box::new(listener));
    }

    /// Sends a command and gives every message that comes back under its id.
    pub(crate) async fn ask(&self, id: &str, command: &impl Serialize) -> Result<Answers, Error> {
        let frame = frame_of(command)?;
        self.ask_with(id, frame, None, None).await
    }

    /// As `ask`, with the whole upload in the same message as the command, when there is one.
    pub(crate) async fn ask_with_media(
        &self,
        id: &str,
        command: &impl Serialize,
        media: Option<Bytes>,
    ) -> Result<(Answers, Written), Error> {
        let frame = match media {
            Some(media) => combined_frame_of(command, &media)?,
            None => frame_of(command)?,
        };
        let (written, is_written) = oneshot::channel();
        let answers = self.ask_with(id, frame, None, Some(written)).await?;
        Ok((answers, is_written))
    }

    /// As `ask`, for a source that uploads. Credit comes only with the upload's events, so that it
    /// arrives while the answers wait to be read.
    pub(crate) async fn ask_to_upload(
        &self,
        id: &str,
        command: &impl Serialize,
    ) -> Result<(Answers, UploadEvents), Error> {
        let (upload_event_sender, upload_events) = mpsc::unbounded_channel();
        let frame = frame_of(command)?;
        let answers = self
            .ask_with(id, frame, Some(upload_event_sender), None)
            .await?;
        Ok((answers, upload_events))
    }

    async fn ask_with(
        &self,
        id: &str,
        frame: Frame,
        upload_event_sender: Option<UploadEventSender>,
        written: Option<oneshot::Sender<()>>,
    ) -> Result<Answers, Error> {
        let (answering, answers) = mpsc::channel(ANSWERS_WAITING_TO_BE_READ);
        let ask = Outgoing::Ask {
            id: id.to_owned(),
            frame,
            answering,
            upload_event_sender,
            written,
        };
        self.queue(ask).await?;
        Ok(answers)
    }

    pub(crate) async fn send(&self, command: &impl Serialize) -> Result<(), Error> {
        let frame = frame_of(command)?;
        self.queue(Outgoing::Send(frame)).await
    }

    pub(crate) async fn send_chunk(&self, file_slice: &[u8]) -> Result<(), Error> {
        let chunk_bytes = [&[CHUNK_OF_UPLOAD], file_slice].concat();
        let frame = Frame::binary(chunk_bytes);
        self.queue(Outgoing::SendChunk(frame)).await
    }

    pub(crate) fn carries_a_source(&self) {
        self.has_carried_a_source.store(true, Ordering::Relaxed);
    }

    pub(crate) fn has_carried_a_source(&self) -> bool {
        self.has_carried_a_source.load(Ordering::Relaxed)
    }

    pub(crate) fn is_closed(&self) -> bool {
        self.outgoing.is_closed()
    }

    async fn queue(&self, outgoing: Outgoing) -> Result<(), Error> {
        let queued = self.outgoing.send(outgoing).await;
        queued.map_err(|_| Error::own(ErrorCode::ConnectionFailed))
    }
}

fn frame_of(command: &impl Serialize) -> Result<Frame, Error> {
    let command_json = command_json_of(command)?;
    Ok(Frame::text(command_json))
}

fn combined_frame_of(command: &impl Serialize, media: &[u8]) -> Result<Frame, Error> {
    let command_json = command_json_of(command)?;
    let command_length = u32::try_from(command_json.len())
        .map_err(|cause| Error::own(ErrorCode::InvalidRequest).caused_by(cause))?;
    let combined_bytes = [
        &[COMBINED_UPLOAD],
        &command_length.to_be_bytes()[..],
        command_json.as_bytes(),
        media,
    ]
    .concat();
    Ok(Frame::binary(combined_bytes))
}

fn command_json_of(command: &impl Serialize) -> Result<String, Error> {
    serde_json::to_string(command)
        .map_err(|cause| Error::own(ErrorCode::InvalidRequest).caused_by(cause))
}

/// A long message goes in parts, so that the socket goes on hearing the server, and a slow link
/// has a write's time for each part rather than for the whole.
fn fragments_of(message: Bytes) -> VecDeque<Frame> {
    let count = message.len().div_ceil(FRAGMENT_BYTES);
    let fragment = |index: usize| {
        let starts_at = index * FRAGMENT_BYTES;
        let ends_at = message.len().min(starts_at + FRAGMENT_BYTES);
        let payload = message.slice(starts_at..ends_at);
        let kind = if index == 0 {
            Data::Binary
        } else {
            Data::Continue
        };
        let is_final = index + 1 == count;
        Frame::Frame(Fragment::message(payload, OpCode::Data(kind), is_final))
    };
    (0..count).map(fragment).collect()
}

struct SocketTask {
    web_socket: Box<dyn WebSocket>,
    asked: HashMap<String, Answering>,
    upload_event_senders: HashMap<String, UploadEventSender>,
    /// The rest of a message that is being sent. No other message can go in between.
    unsent_fragments: VecDeque<Frame>,
    fragments_written: Option<oneshot::Sender<()>>,
    /// A message its reader has no room for yet. Nothing more is received until it is delivered,
    /// so a slow reader makes the server wait.
    undelivered: Option<(Answering, ServerMessage)>,
    listener: Arc<OnceLock<Listener>>,
    heard_since_last_beat: bool,
    /// A long upload may be all that moves on a live connection.
    chunk_left_since_last_beat: bool,
    on_credential_expired: Option<Box<dyn FnOnce() + Send>>,
}

impl SocketTask {
    async fn run(mut self, mut queued: mpsc::Receiver<Outgoing>, mut beats: Interval) {
        let failure = loop {
            let has_undelivered = self.undelivered.is_some();
            let is_sending = !self.unsent_fragments.is_empty();
            let step = tokio::select! {
                outgoing = queued.recv(), if !is_sending => match outgoing {
                    Some(outgoing) => self.send_out(outgoing).await,
                    None => return self.quit().await,
                },
                _ = ready(()), if is_sending => self.send_next_fragment().await,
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
        // Whoever asks from now on hears at once that the socket is lost.
        drop(queued);
        self.fail(failure).await;
    }

    async fn send_out(&mut self, outgoing: Outgoing) -> Result<(), Error> {
        match outgoing {
            Outgoing::Ask {
                id,
                frame,
                answering,
                upload_event_sender,
                written,
            } => {
                if let Some(sender) = upload_event_sender {
                    self.upload_event_senders.insert(id.clone(), sender);
                }
                self.asked.insert(id, answering);
                match frame {
                    Frame::Binary(message) => {
                        self.unsent_fragments = fragments_of(message);
                        self.fragments_written = written;
                        Ok(())
                    }
                    command => {
                        self.send_frame(command).await?;
                        tell_written(written);
                        Ok(())
                    }
                }
            }
            Outgoing::Send(frame) => self.send_frame(frame).await,
            Outgoing::SendChunk(frame) => {
                self.send_frame(frame).await?;
                self.chunk_left_since_last_beat = true;
                Ok(())
            }
        }
    }

    async fn send_next_fragment(&mut self) -> Result<(), Error> {
        if let Some(fragment) = self.unsent_fragments.pop_front() {
            self.send_frame(fragment).await?;
            self.chunk_left_since_last_beat = true;
        }
        if self.unsent_fragments.is_empty() {
            tell_written(self.fragments_written.take());
        }
        Ok(())
    }

    async fn send_frame(&mut self, frame: Frame) -> Result<(), Error> {
        let sending = self.web_socket.send(frame);
        let failure = match time::timeout(HEARTBEAT_INTERVAL, sending).await {
            Ok(Ok(())) => return Ok(()),
            Ok(Err(cause)) => lost(cause),
            Err(_) => Error::own(ErrorCode::ConnectionFailed),
        };
        self.hand_over_what_has_arrived().await;
        Err(failure)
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
        if let Some(listener) = self.listener.get() {
            listener(&received.message);
        }
        if let Some(sender) = id.and_then(|id| self.upload_event_senders.get(id))
            && let Some(event) = UploadEvent::of(&received.message)
        {
            // An upload that is over listens no longer.
            let _ = sender.send(event);
        }
        // Credit says nothing to the reader, who may be too busy to make room for it.
        if matches!(received.message, Message::Credit { .. }) {
            return Ok(());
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
        // After the runtime was busy, a beat and what the server sent are due together.
        if !self.heard_since_last_beat
            && self.undelivered.is_none()
            && let Some(frame) = self.web_socket.next().now_or_never()
        {
            self.receive(frame)?;
        }
        let heard = mem::replace(&mut self.heard_since_last_beat, false);
        let chunk_left = mem::replace(&mut self.chunk_left_since_last_beat, false);
        if !heard && !chunk_left && self.undelivered.is_none() {
            return Err(Error::own(ErrorCode::ConnectionFailed));
        }
        // A ping is a message, which cannot go between the fragments of another.
        if !self.unsent_fragments.is_empty() {
            return Ok(());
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
        for (_, answering) in self.asked.drain() {
            let _ = answering.send(Err(failure.clone())).await;
        }
        // The socket has failed already, so how its close goes changes nothing.
        let _ = time::timeout(HEARTBEAT_INTERVAL, self.web_socket.close()).await;
    }

    /// A write can fail while the last messages wait to be read. Without a `start` a video
    /// would be played again, and without an `end` a finished one would fail.
    async fn hand_over_what_has_arrived(&mut self) {
        loop {
            if let Some((answering, received)) = self.undelivered.take() {
                // A reader that is gone wants neither the message nor the failure.
                let _ = answering.send(Ok(received)).await;
            }
            let Some(frame) = self.web_socket.next().now_or_never() else {
                return;
            };
            if self.receive(frame).is_err() {
                return;
            }
        }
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

fn tell_written(written: Option<oneshot::Sender<()>>) {
    if let Some(written) = written {
        // A sender that is gone no longer waits.
        let _ = written.send(());
    }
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

#[cfg(test)]
mod tests {
    use std::pin::Pin;
    use std::sync::Arc;
    use std::sync::atomic::{AtomicUsize, Ordering};
    use std::task::{Context, Poll, ready};
    use std::time::Duration;

    use bytes::Bytes;
    use futures_util::{Sink, Stream};
    use tokio::task::coop::poll_proceed;
    use tokio::time::{Instant, Sleep, advance, sleep, timeout};
    use tokio_tungstenite::tungstenite::{self, Message as Frame};

    use super::Socket;
    use crate::ErrorCode;
    use crate::protocol::{Command, Message};

    /// A server whose pong is there to be read from `pong_at` on, with nothing to wake the reader
    /// for it, as when the runtime was too busy to hear of it.
    struct Server {
        pong_at: Option<Instant>,
        frames_sent_to_it: Arc<AtomicUsize>,
    }

    impl Stream for Server {
        type Item = tungstenite::Result<Frame>;

        fn poll_next(mut self: Pin<&mut Self>, _: &mut Context) -> Poll<Option<Self::Item>> {
            let has_arrived = self.pong_at.is_some_and(|at| Instant::now() >= at);
            if !has_arrived {
                return Poll::Pending;
            }
            self.pong_at = None;
            Poll::Ready(Some(Ok(Frame::text(r#"{"type":"pong","id":"ping"}"#))))
        }
    }

    impl Sink<Frame> for Server {
        type Error = tungstenite::Error;

        fn poll_ready(self: Pin<&mut Self>, _: &mut Context) -> Poll<tungstenite::Result<()>> {
            Poll::Ready(Ok(()))
        }

        fn start_send(self: Pin<&mut Self>, _: Frame) -> tungstenite::Result<()> {
            self.frames_sent_to_it.fetch_add(1, Ordering::Relaxed);
            Ok(())
        }

        fn poll_flush(self: Pin<&mut Self>, _: &mut Context) -> Poll<tungstenite::Result<()>> {
            Poll::Ready(Ok(()))
        }

        fn poll_close(self: Pin<&mut Self>, _: &mut Context) -> Poll<tungstenite::Result<()>> {
            Poll::Ready(Ok(()))
        }
    }

    #[tokio::test(start_paused = true)]
    async fn a_pong_that_has_arrived_is_read_before_silence_is_judged() {
        // Which of the two the socket takes first is left to chance, so once proves nothing.
        for _ in 0..32 {
            let pong_at = Instant::now() + Duration::from_secs(40);
            let server = Server {
                pong_at: Some(pong_at),
                frames_sent_to_it: Arc::default(),
            };
            let socket = Socket::over(Box::new(server), || {});
            let ping = Command::Ping {
                id: "ping".to_owned(),
            };
            let mut answers = socket.ask("source-1", &ping).await.unwrap();

            let failure = timeout(Duration::from_secs(59), answers.recv()).await;

            assert!(failure.is_err(), "{failure:?}");
        }
    }

    /// There is always another frame, and reading it spends the task's budget as reading a
    /// tokio socket does.
    struct Flood(Server);

    impl Stream for Flood {
        type Item = tungstenite::Result<Frame>;

        fn poll_next(self: Pin<&mut Self>, context: &mut Context) -> Poll<Option<Self::Item>> {
            let budget = ready!(poll_proceed(context));
            budget.made_progress();
            Poll::Ready(Some(Ok(Frame::Pong(Default::default()))))
        }
    }

    impl Sink<Frame> for Flood {
        type Error = tungstenite::Error;

        fn poll_ready(
            mut self: Pin<&mut Self>,
            context: &mut Context,
        ) -> Poll<tungstenite::Result<()>> {
            Pin::new(&mut self.0).poll_ready(context)
        }

        fn start_send(mut self: Pin<&mut Self>, frame: Frame) -> tungstenite::Result<()> {
            Pin::new(&mut self.0).start_send(frame)
        }

        fn poll_flush(
            mut self: Pin<&mut Self>,
            context: &mut Context,
        ) -> Poll<tungstenite::Result<()>> {
            Pin::new(&mut self.0).poll_flush(context)
        }

        fn poll_close(
            mut self: Pin<&mut Self>,
            context: &mut Context,
        ) -> Poll<tungstenite::Result<()>> {
            Pin::new(&mut self.0).poll_close(context)
        }
    }

    #[tokio::test(start_paused = true)]
    async fn a_constant_stream_of_frames_does_not_hold_back_the_pings() {
        let frames_sent: Arc<AtomicUsize> = Arc::default();
        let server = Server {
            pong_at: None,
            frames_sent_to_it: frames_sent.clone(),
        };
        let _socket = Socket::over(Box::new(Flood(server)), || {});

        advance(Duration::from_secs(21)).await;
        for _ in 0..1000 {
            tokio::task::yield_now().await;
        }

        assert_eq!(frames_sent.load(Ordering::Relaxed), 1);
    }

    /// What the server sent is seen to have arrived with the write `arrives_with_write`.
    struct Scripted {
        arrived: Vec<&'static str>,
        arrives_with_write: usize,
        failing_write: Option<usize>,
        writes: usize,
    }

    impl Stream for Scripted {
        type Item = tungstenite::Result<Frame>;

        fn poll_next(mut self: Pin<&mut Self>, _: &mut Context) -> Poll<Option<Self::Item>> {
            if self.writes < self.arrives_with_write {
                return Poll::Pending;
            }
            let has_arrived = !self.arrived.is_empty();
            Poll::Ready(has_arrived.then(|| Ok(Frame::text(self.arrived.remove(0)))))
        }
    }

    impl Sink<Frame> for Scripted {
        type Error = tungstenite::Error;

        fn poll_ready(self: Pin<&mut Self>, _: &mut Context) -> Poll<tungstenite::Result<()>> {
            Poll::Ready(Ok(()))
        }

        fn start_send(mut self: Pin<&mut Self>, _: Frame) -> tungstenite::Result<()> {
            self.writes += 1;
            if self.failing_write == Some(self.writes) {
                return Err(tungstenite::Error::ConnectionClosed);
            }
            Ok(())
        }

        fn poll_flush(self: Pin<&mut Self>, _: &mut Context) -> Poll<tungstenite::Result<()>> {
            Poll::Ready(Ok(()))
        }

        fn poll_close(self: Pin<&mut Self>, _: &mut Context) -> Poll<tungstenite::Result<()>> {
            Poll::Ready(Ok(()))
        }
    }

    /// Takes a frame every 15 seconds, and counts the bytes.
    struct SlowLink {
        bytes_taken: Arc<AtomicUsize>,
        busy: Option<Pin<Box<Sleep>>>,
    }

    impl Stream for SlowLink {
        type Item = tungstenite::Result<Frame>;

        fn poll_next(self: Pin<&mut Self>, _: &mut Context) -> Poll<Option<Self::Item>> {
            Poll::Pending
        }
    }

    impl Sink<Frame> for SlowLink {
        type Error = tungstenite::Error;

        fn poll_ready(self: Pin<&mut Self>, _: &mut Context) -> Poll<tungstenite::Result<()>> {
            Poll::Ready(Ok(()))
        }

        fn start_send(mut self: Pin<&mut Self>, frame: Frame) -> tungstenite::Result<()> {
            if let Frame::Frame(fragment) = frame {
                let byte_count = fragment.payload().len();
                self.bytes_taken.fetch_add(byte_count, Ordering::Relaxed);
                let taking = sleep(Duration::from_secs(15));
                self.busy = Some(Box::pin(taking));
            }
            Ok(())
        }

        fn poll_flush(
            mut self: Pin<&mut Self>,
            context: &mut Context,
        ) -> Poll<tungstenite::Result<()>> {
            if let Some(busy) = &mut self.busy {
                ready!(busy.as_mut().poll(context));
                self.busy = None;
            }
            Poll::Ready(Ok(()))
        }

        fn poll_close(self: Pin<&mut Self>, _: &mut Context) -> Poll<tungstenite::Result<()>> {
            Poll::Ready(Ok(()))
        }
    }

    #[tokio::test(start_paused = true)]
    async fn a_long_upload_on_a_slow_link_is_sent_in_parts_and_keeps_the_socket() {
        let bytes_taken: Arc<AtomicUsize> = Arc::default();
        let server = SlowLink {
            bytes_taken: bytes_taken.clone(),
            busy: None,
        };
        let socket = Socket::over(Box::new(server), || {});
        let ping = Command::Ping {
            id: "ping".to_owned(),
        };
        let media = Bytes::from(vec![0; 200 * 1024]);
        let (mut answers, _) = socket
            .ask_with_media("photo-1", &ping, Some(media))
            .await
            .unwrap();

        let failure = timeout(Duration::from_secs(60), answers.recv()).await;

        assert!(failure.is_err(), "{failure:?}");
        assert!(bytes_taken.load(Ordering::Relaxed) > 200 * 1024);
    }

    #[tokio::test(start_paused = true)]
    async fn an_upload_is_written_only_once_its_last_part_is() {
        let server = SlowLink {
            bytes_taken: Arc::default(),
            busy: None,
        };
        let socket = Socket::over(Box::new(server), || {});
        let ping = Command::Ping {
            id: "ping".to_owned(),
        };
        let media = Bytes::from(vec![0; 200 * 1024]);
        let started_at = Instant::now();
        let (_answers, written) = socket
            .ask_with_media("photo-1", &ping, Some(media))
            .await
            .unwrap();

        written.await.unwrap();

        // Four parts, each taken in 15 seconds.
        assert_eq!(started_at.elapsed(), Duration::from_secs(60));
    }

    #[tokio::test]
    async fn what_has_arrived_is_handed_over_when_a_write_fails() {
        let server = Scripted {
            arrived: vec![
                r#"{"type":"start","id":"source-1"}"#,
                r#"{"type":"end","id":"source-1","reason":"eos"}"#,
            ],
            arrives_with_write: 2,
            failing_write: Some(2),
            writes: 0,
        };
        let socket = Socket::over(Box::new(server), || {});
        let ping = Command::Ping {
            id: "ping".to_owned(),
        };
        let mut answers = socket.ask("source-1", &ping).await.unwrap();

        socket.send(&ping).await.unwrap();

        let mut received = Vec::new();
        while let Some(answer) = answers.recv().await {
            received.push(answer.map(|answer| answer.message));
        }
        assert!(
            matches!(
                received[..],
                [Ok(Message::Start { .. }), Ok(Message::End { .. })]
            ),
            "{received:?}"
        );
    }

    #[tokio::test]
    async fn nothing_is_read_after_an_unreadable_message() {
        let server = Scripted {
            arrived: vec![
                "not a message",
                r#"{"type":"end","id":"source-1","reason":"eos"}"#,
            ],
            arrives_with_write: 1,
            failing_write: None,
            writes: 0,
        };
        let socket = Socket::over(Box::new(server), || {});
        let ping = Command::Ping {
            id: "ping".to_owned(),
        };
        let mut answers = socket.ask("source-1", &ping).await.unwrap();

        let first = answers.recv().await;

        let code = first.and_then(Result::err).map(|failure| failure.code);
        assert_eq!(code, Some(ErrorCode::UnexpectedAnswer));
    }
}
