use tokio::sync::Mutex;
use tokio::time::Instant;

use crate::client::Service;
use crate::open_source::{OpenSource, TryTime, failure_in};
use crate::photo_answer::{PhotoAnswer, collect, result_of};
use crate::photo_origin::{PhotoOrigin, origin_of};
use crate::playback::status_of;
use crate::protocol::Message;
use crate::relay::relayed;
use crate::retry::Tries;
use crate::room::Room;
use crate::run_event::Report;
use crate::shared_socket::SharedSocket;
use crate::{Client, Error, ErrorCode, Photo, PopInput, RunEvent, Source};

/// Sends photos over the socket they share.
pub(crate) struct PhotoSender {
    client: Client,
    shared_socket: SharedSocket,
    /// A photo is read and sent in its turn, so that only one is ever open or in memory on its way
    /// out. It holds how many were sent.
    sending_turn: Mutex<u64>,
    room: Room,
}

impl PhotoSender {
    pub(crate) fn new(client: Client, pop: PopInput) -> Self {
        let shared_socket = SharedSocket::new(client.clone(), pop);
        Self {
            client,
            shared_socket,
            sending_turn: Mutex::new(0),
            room: Room::default(),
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
            let photos_left_before = self.room.enter();
            let sending = self.send_once(photo, report, answer, &mut tries);
            let failure = match sending.await {
                Ok(()) => {
                    self.room.leave();
                    break;
                }
                Err(failure) => failure,
            };
            if failure.code == ErrorCode::QueueFull
                && let Some(room_freed) = self.room.refused(photos_left_before)
            {
                let waiting_since = Instant::now();
                let _ = room_freed.await;
                tries.leave_out(waiting_since.elapsed());
                continue;
            }
            self.room.leave();
            tries.wait_after(failure, random, Some(report)).await?;
        }
        let source = Source::Photo(Box::new(photo.clone()));
        result_of(source, answer.clone())
    }

    async fn send_once(
        &self,
        photo: &Photo,
        report: &Report,
        answer: &mut PhotoAnswer,
        tries: &mut Tries,
    ) -> Result<(), Error> {
        let Service { settings, .. } = self.client.service()?;
        let mut try_time = TryTime(settings.try_timeout);
        let socket = try_time.wait_for(self.shared_socket.socket()).await?;
        let mut open_source = {
            let waiting_since = Instant::now();
            let mut photos_sent = self.sending_turn.lock().await;
            tries.leave_out(waiting_since.elapsed());
            let open_file = self.client.open_file();
            let PhotoOrigin { set_source, media } = origin_of(&photo.image, open_file).await?;
            *photos_sent += 1;
            let id = format!("photo-{photos_sent}");
            let command = photo.options.set_source(&id, set_source);
            let asking = socket.ask_with_media(&id, &command, media);
            let (answers, written) = try_time.wait_for(asking).await?;
            let open_source = OpenSource::new(socket, id, answers);
            // The turn lasts until the photo has left, so that the next one's try does not count
            // the wait behind it. A socket that is lost says so in the answers.
            let leaving = async {
                let _ = written.await;
                Ok(())
            };
            try_time.wait_for(leaving).await?;
            open_source
        };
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

/// A photo that the plain request cannot carry, over a socket of its own.
pub(crate) async fn send_over_own_socket(
    client: Client,
    pop: PopInput,
    photo: Photo,
    report: &Report,
) -> Result<crate::Result, Error> {
    relayed(report, |report| async move {
        let sender = PhotoSender::new(client, pop);
        let mut answer = PhotoAnswer::default();
        sender.send(&photo, &report, &mut answer).await
    })
    .await
}
