use std::sync::Arc;

use tokio::sync::{Mutex, MutexGuard};
use tokio::time::Instant;

use crate::client::Service;
use crate::list_run::ListProgress;
use crate::open_source::{OpenSource, TryTime, failure_in};
use crate::photo_answer::{PhotoAnswer, collect, result_of};
use crate::photo_origin::{PhotoOrigin, origin_of};
use crate::playback::status_of;
use crate::protocol::Message;
use crate::retry::Tries;
use crate::room::Room;
use crate::run_event::Report;
use crate::shared_socket::SharedSocket;
use crate::{Client, Error, ErrorCode, Photo, PopInput, RunEvent, Source};

/// A try that did not end with the photo's end.
struct FailedTry {
    failure: Error,
    /// How many photos had departed when this one was sent. `None` when it never was: only a photo
    /// that EyePop got can wait for room.
    departures_when_sent: Option<u64>,
}

struct SentPhoto {
    open_source: OpenSource,
    departures_when_sent: u64,
}

/// Sends photos over the socket they share.
pub(crate) struct PhotoSender {
    client: Client,
    shared_socket: SharedSocket,
    /// A photo is read and sent in its turn, so that only one is ever open or in memory on its way
    /// out. It holds how many were sent.
    sending_turn: Mutex<u64>,
    room: Room,
    list: Arc<ListProgress>,
}

impl PhotoSender {
    pub(crate) fn new(client: Client, pop: PopInput, list: Arc<ListProgress>) -> Self {
        let shared_socket = SharedSocket::new(client.clone(), pop);
        Self {
            client,
            shared_socket,
            sending_turn: Mutex::new(0),
            room: Room::default(),
            list,
        }
    }

    /// Sends a photo until EyePop ends it. `answer` is left with what the last try got.
    pub(crate) async fn send(
        &self,
        photo: &Photo,
        report: &Report,
        answer: &mut PhotoAnswer,
    ) -> Result<crate::Result, Error> {
        let Service {
            settings, random, ..
        } = self.client.service()?;
        let mut tries = Tries::within(settings.timeout);
        loop {
            *answer = PhotoAnswer::default();
            self.room.enter();
            let sending = self.send_once(photo, report, answer, &mut tries);
            let failed = match sending.await {
                Ok(()) => {
                    self.room.leave();
                    break;
                }
                Err(failed) => failed,
            };
            if failed.failure.code == ErrorCode::QueueFull
                && let Some(departures) = failed.departures_when_sent
                && let Some(room_freed) = self.room.refused(departures)
            {
                let waiting_since = Instant::now();
                let _ = room_freed.await;
                tries.leave_out(waiting_since.elapsed());
                continue;
            }
            self.room.leave();
            tries
                .wait_after(failed.failure, random, Some(report))
                .await?;
        }
        let source = Source::Photo(Box::new(photo.clone()));
        result_of(source, answer.clone())
    }

    /// The count of photos sent, held by the one whose turn it is to send.
    async fn turn(&self, tries: &mut Tries) -> MutexGuard<'_, u64> {
        let waiting_since = Instant::now();
        let photos_sent = self.sending_turn.lock().await;
        tries.leave_out(waiting_since.elapsed());
        photos_sent
    }

    async fn send_once(
        &self,
        photo: &Photo,
        report: &Report,
        answer: &mut PhotoAnswer,
        tries: &mut Tries,
    ) -> Result<(), FailedTry> {
        let never_sent = |failure| FailedTry {
            failure,
            departures_when_sent: None,
        };
        let Service { settings, .. } = self.client.service().map_err(never_sent)?;
        let mut try_time = TryTime(settings.try_timeout);
        let sent = self
            .put_on_socket(photo, tries, &mut try_time)
            .await
            .map_err(never_sent)?;
        let departures_when_sent = Some(sent.departures_when_sent);
        let hearing = self.hear_out(sent.open_source, report, answer, tries, &mut try_time);
        hearing.await.map_err(|failure| FailedTry {
            failure,
            departures_when_sent,
        })
    }

    async fn put_on_socket(
        &self,
        photo: &Photo,
        tries: &mut Tries,
        try_time: &mut TryTime,
    ) -> Result<SentPhoto, Error> {
        // A socket lost before the photo was sent on it, while it waited for its turn or its file
        // was read, is no failed try. The turn is given back first, so that no photo waits behind
        // this one's opening. Looking before reading too spares a read for a socket that is gone.
        let (socket, mut photos_sent, origin) = loop {
            let socket = try_time.count(self.shared_socket.socket()).await?;
            let photos_sent = self.turn(tries).await;
            if socket.is_closed() {
                continue;
            }
            let origin = origin_of(&photo.image, self.client.open_file()).await?;
            if !socket.is_closed() {
                break (socket, photos_sent, origin);
            }
        };
        if let Some(refusal) = self.list.refusal() {
            return Err(refusal);
        }
        self.list.watch_photos(&socket);
        let PhotoOrigin { set_source, media } = origin;
        *photos_sent += 1;
        let id = format!("photo-{photos_sent}");
        let command = photo.options.set_source(&id, set_source);
        let asking = socket.ask_with_media(&id, &command, media);
        let (answers, written) = try_time.wait_for(asking).await?;
        socket.carries_a_source();
        let open_source = OpenSource::new(socket, id, answers);
        // The turn lasts until the photo has left, so that the next one's try does not count the
        // wait behind it. A socket that is lost says so in the answers.
        let leaving = async {
            let _ = written.await;
            Ok(())
        };
        try_time.wait_for(leaving).await?;
        Ok(SentPhoto {
            open_source,
            departures_when_sent: self.room.departures(),
        })
    }

    /// Reads what EyePop says about a sent photo, up to its end.
    async fn hear_out(
        &self,
        mut open_source: OpenSource,
        report: &Report,
        answer: &mut PhotoAnswer,
        tries: &mut Tries,
        try_time: &mut TryTime,
    ) -> Result<(), Error> {
        let mut is_in_line = false;
        loop {
            let received = if is_in_line {
                // A wait in line behind other photos is no part of the try.
                let waiting_since = Instant::now();
                let received = open_source.next().await;
                tries.leave_out(waiting_since.elapsed());
                received?
            } else {
                try_time.wait_for(open_source.next()).await?
            };
            let has_started = matches!(received.message, Message::Start { .. });
            is_in_line = !has_started && (is_in_line || !answer.is_answered());
            if let Some(status) = status_of(&received.message) {
                let _ = report.send(RunEvent::Status(status)).await;
            }
            let failure = failure_in(&received.message);
            let has_ended = matches!(received.message, Message::End { .. });
            collect(answer, received);
            if let Some(failure) = failure {
                return Err(failure);
            }
            if has_ended {
                return Ok(());
            }
        }
    }
}
