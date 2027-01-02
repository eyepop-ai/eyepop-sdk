use std::future::IntoFuture;
use std::marker::PhantomData;
use std::mem;
use std::path::{Path, PathBuf};
use std::pin::Pin;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError, Weak};
use std::task::{Context, Poll};

use bytes::Bytes;
use futures_core::Stream;
use futures_util::StreamExt;
use tokio::sync::{mpsc, watch};

use crate::http::BoxFuture;
use crate::media_run::play_media;
use crate::playback::{Playback, end_of};
use crate::{Client, Error, ErrorCode, Media, Photo, PopInput, RunEnd, RunEndReason, RunEvent};

#[must_use = "a run does nothing until it is awaited or its stream is read"]
pub struct Run<Output = ()> {
    play: Arc<Mutex<Play>>,
    reported: mpsc::Receiver<RunEvent>,
    end_if_closed: watch::Receiver<RunEnd>,
    output: PhantomData<fn() -> Output>,
}

impl<Output> Run<Output> {
    fn new<Playing>(
        play: impl FnOnce(mpsc::Sender<RunEvent>, watch::Sender<RunEnd>) -> Playing,
    ) -> Self
    where
        Playing: Future<Output = Result<(), Error>> + Send + 'static,
    {
        let (report, reported) = mpsc::channel(1);
        let nothing_played = end_of(&Playback::new());
        let (ending, end_if_closed) = watch::channel(nothing_played);
        let playing = Box::pin(play(report, ending));
        let unread_play = Play::Unread(playing);
        Self {
            play: Arc::new(Mutex::new(unread_play)),
            reported,
            end_if_closed,
            output: PhantomData,
        }
    }

    pub(crate) fn closer(&self) -> Closer {
        Closer(Arc::downgrade(&self.play))
    }
}

// Shared, so that a pipeline can stop a run that nobody is reading.
enum Play {
    Unread(BoxFuture<Result<(), Error>>),
    Playing(BoxFuture<Result<(), Error>>),
    Failed(Error),
    Stopped,
    Over,
}

impl Play {
    fn advance(&mut self, context: &mut Context) {
        *self = match mem::replace(self, Self::Over) {
            Self::Unread(mut playing) | Self::Playing(mut playing) => {
                match playing.as_mut().poll(context) {
                    Poll::Pending => Self::Playing(playing),
                    Poll::Ready(Ok(())) => Self::Over,
                    Poll::Ready(Err(failure)) => Self::Failed(failure),
                }
            }
            done => done,
        };
    }

    fn close(&mut self) {
        *self = match mem::replace(self, Self::Over) {
            Self::Unread(_) => Self::Failed(Error::own(ErrorCode::PipelineClosed)),
            Self::Playing(_) => Self::Stopped,
            done => done,
        };
    }
}

fn locked(play: &Mutex<Play>) -> MutexGuard<'_, Play> {
    play.lock().unwrap_or_else(PoisonError::into_inner)
}

pub(crate) struct Closer(Weak<Mutex<Play>>);

impl Closer {
    pub(crate) fn has_a_run(&self) -> bool {
        self.0.strong_count() > 0
    }

    pub(crate) fn close(&self) {
        if let Some(play) = self.0.upgrade() {
            locked(&play).close();
        }
    }
}

impl<Output> Stream for Run<Output> {
    type Item = Result<RunEvent, Error>;

    fn poll_next(mut self: Pin<&mut Self>, context: &mut Context) -> Poll<Option<Self::Item>> {
        locked(&self.play).advance(context);
        match self.reported.poll_recv(context) {
            Poll::Ready(Some(event)) => Poll::Ready(Some(Ok(event))),
            Poll::Ready(None) => {
                let mut play = locked(&self.play);
                let last_item = match mem::replace(&mut *play, Play::Over) {
                    Play::Failed(failure) => Some(Err(failure)),
                    Play::Stopped => {
                        let run_end = self.end_if_closed.borrow().clone();
                        Some(Ok(RunEvent::End(run_end)))
                    }
                    _ => None,
                };
                Poll::Ready(last_item)
            }
            Poll::Pending => Poll::Pending,
        }
    }
}

impl IntoFuture for Run<crate::Result> {
    type Output = Result<crate::Result, Error>;
    type IntoFuture = BoxFuture<Self::Output>;

    fn into_future(mut self) -> Self::IntoFuture {
        let answering = async move {
            while let Some(event) = self.next().await {
                match event? {
                    RunEvent::Result(result) => return Ok(result),
                    RunEvent::End(end) if end.reason == RunEndReason::Stopped => {
                        return Err(Error::own(ErrorCode::Stopped));
                    }
                    _ => {}
                }
            }
            let message = "The result of this run was already read from its stream.".to_owned();
            Err(Error::new(ErrorCode::InvalidRequest, message))
        };
        Box::pin(answering)
    }
}

pub trait IntoRun: sealed::Sealed {}

impl<Given: sealed::Sealed> IntoRun for Given {}

pub(crate) mod sealed {
    use super::Run;
    use crate::{Client, PopInput};

    pub trait Sealed {
        type Output;

        fn into_run(self, client: Client, pop: PopInput) -> Run<Self::Output>;
    }
}

impl sealed::Sealed for Photo {
    type Output = crate::Result;

    fn into_run(self, client: Client, pop: PopInput) -> Run<Self::Output> {
        Run::new(|report, end_if_closed| async move {
            let result = client.send_photo(pop, self, &report).await?;
            let run_end = RunEnd {
                compute_units: result.compute_units,
                reason: RunEndReason::Eos,
                dropped_frames: None,
            };
            end_if_closed.send_replace(run_end.clone());
            let events = [RunEvent::Result(result), RunEvent::End(run_end)];
            for event in events {
                let _ = report.send(event).await;
            }
            Ok(())
        })
    }
}

impl sealed::Sealed for Vec<u8> {
    type Output = crate::Result;

    fn into_run(self, client: Client, pop: PopInput) -> Run<Self::Output> {
        let photo = Photo::from(self);
        photo.into_run(client, pop)
    }
}

impl sealed::Sealed for Bytes {
    type Output = crate::Result;

    fn into_run(self, client: Client, pop: PopInput) -> Run<Self::Output> {
        let photo = Photo::from(self);
        photo.into_run(client, pop)
    }
}

impl sealed::Sealed for Media {
    type Output = ();

    fn into_run(self, client: Client, pop: PopInput) -> Run {
        Run::new(|report, end_if_closed| play_media(client, pop, self, report, end_if_closed))
    }
}

impl sealed::Sealed for &str {
    type Output = ();

    fn into_run(self, client: Client, pop: PopInput) -> Run {
        let media = Media::url(self);
        media.into_run(client, pop)
    }
}

impl sealed::Sealed for String {
    type Output = ();

    fn into_run(self, client: Client, pop: PopInput) -> Run {
        let media = Media::url(self);
        media.into_run(client, pop)
    }
}

impl sealed::Sealed for &Path {
    type Output = ();

    fn into_run(self, client: Client, pop: PopInput) -> Run {
        let media = Media::path_or_address(self);
        media.into_run(client, pop)
    }
}

impl sealed::Sealed for PathBuf {
    type Output = ();

    fn into_run(self, client: Client, pop: PopInput) -> Run {
        let media = Media::path_or_address(&self);
        media.into_run(client, pop)
    }
}
