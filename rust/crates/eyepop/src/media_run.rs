use std::future::pending;
use std::sync::Arc;
use std::time::Duration;

use tokio::sync::{oneshot, watch};

use crate::client::Service;
use crate::http::BoxFuture;
use crate::list_run::ListProgress;
use crate::open_source::{OpenSource, TryTime, failure_in};
use crate::playback::{Playback, end_of, on_drop, on_message};
use crate::protocol::Message;
use crate::retry::Tries;
use crate::run_event::Report;
use crate::server_message::ServerMessage;
use crate::socket::UploadEvents;
use crate::uploader::{MediaBytes, UploadedMedia, send_upload};
use crate::{Client, Error, Media, PopInput, RunEnd, RunEvent, Source};

const SOURCE_ID: &str = "source-1";

/// A source that was set, and the upload that goes with it. The upload is a future of its own,
/// run beside whatever reads the source's messages, so that it goes on while an event waits for
/// the app.
struct SentSource {
    open_source: OpenSource,
    /// Ends only if the upload fails.
    uploading: BoxFuture<Error>,
    /// Says that every byte was sent.
    uploaded: Option<oneshot::Receiver<()>>,
}

impl SentSource {
    fn new(open_source: OpenSource) -> Self {
        Self {
            open_source,
            uploading: Box::pin(pending()),
            uploaded: None,
        }
    }

    fn with_upload(
        open_source: OpenSource,
        media_bytes: MediaBytes,
        upload_events: UploadEvents,
    ) -> Self {
        let socket = open_source.socket.clone();
        let (all_sent, uploaded) = oneshot::channel();
        let uploading = async move {
            let sending = send_upload(socket, SOURCE_ID, media_bytes, upload_events);
            if let Err(failure) = sending.await {
                return failure;
            }
            // A source that is no longer starting does not ask.
            let _ = all_sent.send(());
            pending().await
        };
        Self {
            open_source,
            uploading: Box::pin(uploading),
            uploaded: Some(uploaded),
        }
    }
}

pub(crate) async fn play_media(
    client: Client,
    pop: PopInput,
    media: Media,
    report: Report,
    end_if_closed: watch::Sender<RunEnd>,
    list: Arc<ListProgress>,
) -> Result<(), Error> {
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
    let uploaded_media = UploadedMedia::of(&media.origin)?;
    let source = Source::Media(Box::new(media.clone()));
    let mut media_run = MediaRun {
        client: &client,
        pop,
        media,
        uploaded_media,
        source,
        report,
        end_if_closed,
        list,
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
        if !media_run.can_be_sent_again().await {
            return Err(failure);
        }
        let report = &media_run.report;
        tries.wait_after(failure, random, Some(report)).await?;
    }
}

struct MediaRun<'a> {
    client: &'a Client,
    pop: PopInput,
    media: Media,
    uploaded_media: Option<UploadedMedia>,
    source: Source,
    report: Report,
    end_if_closed: watch::Sender<RunEnd>,
    list: Arc<ListProgress>,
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
    uploading: BoxFuture<Error>,
    progress: Progress,
}

impl MediaRun<'_> {
    /// One try, from opening a socket until EyePop plays the source.
    async fn start(&mut self, try_timeout: Duration) -> Result<Started, Error> {
        let playback_so_far = self.playback.clone();
        self.playback = on_drop(playback_so_far);
        let mut try_time = TryTime(try_timeout);
        let setting_the_source = self.set_source();
        let SentSource {
            mut open_source,
            mut uploading,
            uploaded,
        } = try_time.wait_for(setting_the_source).await?;
        let until_playing = self.until_playing(&mut open_source, uploaded, try_time, try_timeout);
        let progress = tokio::select! {
            progress = until_playing => progress?,
            failure = &mut uploading => return Err(failure),
        };
        Ok(Started {
            open_source,
            uploading,
            progress,
        })
    }

    /// An upload's time does not count: EyePop's first answer starts it, and once every byte is
    /// sent EyePop has a whole try's time to play the source.
    async fn until_playing(
        &mut self,
        open_source: &mut OpenSource,
        mut uploaded: Option<oneshot::Receiver<()>>,
        mut try_time: TryTime,
        try_timeout: Duration,
    ) -> Result<Progress, Error> {
        let mut is_answered = false;
        loop {
            let next_message = open_source.next();
            let received = match &mut uploaded {
                Some(uploaded) if is_answered => tokio::select! {
                    received = next_message => Some(received?),
                    _ = uploaded => None,
                },
                _ => Some(try_time.wait_for(next_message).await?),
            };
            let Some(received) = received else {
                uploaded = None;
                try_time = TryTime(try_timeout);
                continue;
            };
            is_answered = true;
            let progress = self.tell(received).await?;
            if progress != Progress::Starting {
                return Ok(progress);
            }
        }
    }

    /// A file is opened first, so that one that cannot be read never reaches EyePop.
    async fn set_source(&self) -> Result<SentSource, Error> {
        let media_bytes = match &self.uploaded_media {
            Some(uploaded_media) => {
                let open_file = self.client.open_file();
                Some(uploaded_media.open(open_file).await?)
            }
            None => None,
        };
        let socket = self.client.open_pipeline(&self.pop).await?;
        self.list.watch_media(&socket);
        let set_source = self.media.set_source(SOURCE_ID);
        let open_source = |answers| OpenSource::new(socket.clone(), SOURCE_ID, answers);
        let Some(media_bytes) = media_bytes else {
            let answers = socket.ask(SOURCE_ID, &set_source).await?;
            return Ok(SentSource::new(open_source(answers)));
        };
        let (answers, upload_events) = socket.ask_to_upload(SOURCE_ID, &set_source).await?;
        let open_source = open_source(answers);
        Ok(SentSource::with_upload(
            open_source,
            media_bytes,
            upload_events,
        ))
    }

    async fn can_be_sent_again(&self) -> bool {
        match &self.uploaded_media {
            Some(uploaded_media) => uploaded_media.can_be_sent_again().await,
            None => true,
        }
    }

    async fn play_to_end(&mut self, started: Started) -> Result<(), Error> {
        let Started {
            mut open_source,
            mut uploading,
            mut progress,
        } = started;
        let until_ended = async {
            while progress != Progress::Ended {
                let received = open_source.next().await?;
                progress = self.tell(received).await?;
            }
            Ok(())
        };
        tokio::select! {
            ended = until_ended => ended?,
            failure = &mut uploading => return Err(failure),
        }
        // The socket closes now, however long the app takes to read the end.
        drop(uploading);
        drop(open_source);
        let run_end = end_of(&self.playback);
        let _ = self.report.send(RunEvent::End(run_end)).await;
        Ok(())
    }

    async fn tell(&mut self, received: ServerMessage) -> Result<Progress, Error> {
        let failure = failure_in(&received.message);
        let progress = match received.message {
            Message::Start { .. } => Progress::Playing,
            Message::End { .. } => Progress::Ended,
            _ => Progress::Starting,
        };
        let playback = self.playback.clone();
        let step = on_message(playback, received, &self.source);
        self.playback = step.playback;
        // A source that fails has used compute units and dropped frames too.
        self.end_if_closed.send_replace(end_of(&self.playback));
        if let Some(failure) = failure {
            return Err(failure);
        }
        if let Some(event) = step.event {
            let _ = self.report.send(event).await;
        }
        Ok(progress)
    }
}
