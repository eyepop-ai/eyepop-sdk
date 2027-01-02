use std::future::IntoFuture;
use std::marker::PhantomData;
use std::panic::resume_unwind;
use std::path::{Path, PathBuf};
use std::pin::Pin;
use std::sync::Arc;
use std::task::{Context, Poll};

use bytes::Bytes;
use futures_core::Stream;
use futures_util::StreamExt;
use tokio::sync::{mpsc, oneshot, watch};
use tokio::task::JoinSet;

use crate::http::BoxFuture;
use crate::list_run::play_list;
use crate::media_run::play_media;
use crate::playback::{Playback, end_of};
use crate::relay::relayed;
use crate::run_event::Report;
use crate::{Error, ErrorCode, Media, Photo, RunEnd, RunEndReason, RunEvent, Source};
use sealed::Connected;

#[must_use = "a run does nothing until it is awaited or its stream is read"]
pub struct Run<Output = ()> {
    playing: Option<BoxFuture<Result<(), Error>>>,
    reported: mpsc::Receiver<RunEvent>,
    failure: Option<Error>,
    /// The results of a list of photos, in its order.
    listed: Option<oneshot::Receiver<Vec<crate::Result>>>,
    output: PhantomData<fn() -> Output>,
}

impl<Output> Run<Output> {
    fn new<Playing>(
        pipeline: Option<watch::Receiver<()>>,
        play: impl FnOnce(Report, watch::Sender<RunEnd>) -> Playing,
    ) -> Self
    where
        Playing: Future<Output = Result<(), Error>> + Send + 'static,
    {
        let (report, reported) = mpsc::channel(1);
        let nothing_played = end_of(&Playback::new());
        let (end_if_closed, latest_end) = watch::channel(nothing_played);
        let source_playing = play(report.clone(), end_if_closed);
        let playing = under(pipeline, source_playing, report, latest_end);
        Self::reading(playing, reported)
    }

    /// A run whose results wait for the app apart from what plays, so that closing the pipeline
    /// loses none of them. `play` also gets the report they go to, which never makes it wait.
    fn keeping_results<Playing>(
        pipeline: Option<watch::Receiver<()>>,
        play: impl FnOnce(Report, Report, watch::Sender<RunEnd>) -> Playing + Send + 'static,
    ) -> Self
    where
        Playing: Future<Output = Result<(), Error>> + Send + 'static,
    {
        let (report, reported) = mpsc::channel(1);
        let nothing_played = end_of(&Playback::new());
        let (end_if_closed, latest_end) = watch::channel(nothing_played);
        let playing = async move {
            relayed(&report, |kept| {
                let source_playing = play(report.clone(), kept.clone(), end_if_closed);
                under(pipeline, source_playing, kept, latest_end)
            })
            .await
        };
        Self::reading(Box::pin(playing), reported)
    }

    fn reading(playing: BoxFuture<Result<(), Error>>, reported: mpsc::Receiver<RunEvent>) -> Self {
        Self {
            playing: Some(playing),
            reported,
            failure: None,
            listed: None,
            output: PhantomData,
        }
    }
}

fn under(
    pipeline: Option<watch::Receiver<()>>,
    source_playing: impl Future<Output = Result<(), Error>> + Send + 'static,
    end_report: Report,
    latest_end: watch::Receiver<RunEnd>,
) -> BoxFuture<Result<(), Error>> {
    match pipeline {
        Some(pipeline) => Box::pin(in_pipeline(
            pipeline,
            source_playing,
            end_report,
            latest_end,
        )),
        None => Box::pin(on_its_own(source_playing)),
    }
}

/// Plays in a task of its own from the first poll on, so EyePop is answered while the app is
/// busy. Dropping this ends the task.
async fn on_its_own(
    playing: impl Future<Output = Result<(), Error>> + Send + 'static,
) -> Result<(), Error> {
    let mut task = JoinSet::new();
    task.spawn(playing);
    match task.join_next().await {
        Some(Ok(outcome)) => outcome,
        Some(Err(failure)) if failure.is_panic() => resume_unwind(failure.into_panic()),
        // The task was cancelled, as when its runtime shuts down.
        _ => Err(Error::own(ErrorCode::ConnectionFailed)),
    }
}

async fn in_pipeline(
    mut pipeline: watch::Receiver<()>,
    source_playing: impl Future<Output = Result<(), Error>> + Send + 'static,
    report: Report,
    end_if_closed: watch::Receiver<RunEnd>,
) -> Result<(), Error> {
    if pipeline.has_changed().is_err() {
        return Err(Error::own(ErrorCode::PipelineClosed));
    }
    let playing_until_closed = async move {
        let outcome = tokio::select! {
            biased;
            _ = pipeline.changed() => None,
            outcome = source_playing => Some(outcome),
        };
        if let Some(outcome) = outcome {
            return outcome;
        }
        let run_end = end_if_closed.borrow().clone();
        let _ = report.send(RunEvent::End(run_end)).await;
        Ok(())
    };
    on_its_own(playing_until_closed).await
}

impl<Output> Stream for Run<Output> {
    type Item = Result<RunEvent, Error>;

    fn poll_next(mut self: Pin<&mut Self>, context: &mut Context) -> Poll<Option<Self::Item>> {
        if let Some(playing) = &mut self.playing
            && let Poll::Ready(outcome) = playing.as_mut().poll(context)
        {
            self.playing = None;
            self.failure = outcome.err();
        }
        match self.reported.poll_recv(context) {
            Poll::Ready(Some(event)) => Poll::Ready(Some(Ok(event))),
            // A task lets go of its report sender before its outcome can be read.
            Poll::Ready(None) if self.playing.is_some() => Poll::Pending,
            Poll::Ready(None) => Poll::Ready(self.failure.take().map(Err)),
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

impl IntoFuture for Run<Vec<crate::Result>> {
    type Output = Result<Vec<crate::Result>, Error>;
    type IntoFuture = BoxFuture<Self::Output>;

    fn into_future(mut self) -> Self::IntoFuture {
        let answering = async move {
            while let Some(event) = self.next().await {
                if let RunEvent::End(end) = event?
                    && end.reason == RunEndReason::Stopped
                {
                    return Err(Error::own(ErrorCode::Stopped));
                }
            }
            let listed = self
                .listed
                .as_mut()
                .and_then(|listed| listed.try_recv().ok());
            listed.ok_or_else(|| Error::own(ErrorCode::Stopped))
        };
        Box::pin(answering)
    }
}

pub trait IntoRun: sealed::Sealed {}

impl<Given: sealed::Sealed> IntoRun for Given {}

pub(crate) mod sealed {
    use tokio::sync::watch;

    use super::Run;
    use crate::{Client, PopInput};

    pub struct Connected {
        pub(crate) client: Client,
        pub(crate) pop: PopInput,
        pub(crate) pipeline: Option<watch::Receiver<()>>,
    }

    pub trait Sealed {
        type Output;

        fn into_run(self, connected: Connected) -> Run<Self::Output>;
    }
}

fn photo_run<Output>(connected: Connected, photo: Photo) -> Run<Output> {
    let Connected {
        client,
        pop,
        pipeline,
    } = connected;
    Run::keeping_results(pipeline, |_, kept, _| async move {
        let result = client.send_photo(pop, photo, &kept).await?;
        let run_end = RunEnd {
            compute_units: result.compute_units,
            reason: RunEndReason::Eos,
            dropped_frames: None,
        };
        // As for a list, nothing may come between the result and the pipeline's closing.
        let _ = kept.try_send(RunEvent::Result(result));
        let _ = kept.try_send(RunEvent::End(run_end));
        Ok(())
    })
}

impl sealed::Sealed for Photo {
    type Output = crate::Result;

    fn into_run(self, connected: Connected) -> Run<Self::Output> {
        photo_run(connected, self)
    }
}

impl sealed::Sealed for Source {
    type Output = ();

    fn into_run(self, connected: Connected) -> Run {
        match self {
            Source::Photo(photo) => photo_run(connected, *photo),
            Source::Media(media) => media.into_run(connected),
        }
    }
}

impl sealed::Sealed for Vec<Source> {
    type Output = ();

    fn into_run(self, connected: Connected) -> Run {
        let Connected {
            client,
            pop,
            pipeline,
        } = connected;
        Run::keeping_results(pipeline, |report, kept, end_if_closed| {
            play_list(client, pop, self, report, kept, end_if_closed, None)
        })
    }
}

impl sealed::Sealed for Vec<Media> {
    type Output = ();

    fn into_run(self, connected: Connected) -> Run {
        let sources: Vec<_> = self.into_iter().map(Source::from).collect();
        sources.into_run(connected)
    }
}

impl sealed::Sealed for Vec<&str> {
    type Output = ();

    fn into_run(self, connected: Connected) -> Run {
        let media_sources: Vec<_> = self.into_iter().map(Media::url).collect();
        media_sources.into_run(connected)
    }
}

impl sealed::Sealed for Vec<String> {
    type Output = ();

    fn into_run(self, connected: Connected) -> Run {
        let media_sources: Vec<_> = self.into_iter().map(Media::url).collect();
        media_sources.into_run(connected)
    }
}

impl sealed::Sealed for Vec<PathBuf> {
    type Output = ();

    fn into_run(self, connected: Connected) -> Run {
        let as_media = |path: PathBuf| Media::path_or_address(&path);
        let media_sources: Vec<_> = self.into_iter().map(as_media).collect();
        media_sources.into_run(connected)
    }
}

impl sealed::Sealed for Vec<u8> {
    type Output = crate::Result;

    fn into_run(self, connected: Connected) -> Run<Self::Output> {
        let photo = Photo::from(self);
        photo.into_run(connected)
    }
}

impl sealed::Sealed for Bytes {
    type Output = crate::Result;

    fn into_run(self, connected: Connected) -> Run<Self::Output> {
        let photo = Photo::from(self);
        photo.into_run(connected)
    }
}

impl sealed::Sealed for Vec<Photo> {
    type Output = Vec<crate::Result>;

    fn into_run(self, connected: Connected) -> Run<Self::Output> {
        let Connected {
            client,
            pop,
            pipeline,
        } = connected;
        let (listing, listed) = oneshot::channel();
        let sources = self.into_iter().map(Source::from).collect();
        let mut run = Run::keeping_results(pipeline, |report, kept, end_if_closed| {
            let listing = Some(listing);
            play_list(client, pop, sources, report, kept, end_if_closed, listing)
        });
        run.listed = Some(listed);
        run
    }
}

impl sealed::Sealed for Vec<Vec<u8>> {
    type Output = Vec<crate::Result>;

    fn into_run(self, connected: Connected) -> Run<Self::Output> {
        let photos: Vec<_> = self.into_iter().map(Photo::from).collect();
        photos.into_run(connected)
    }
}

impl sealed::Sealed for Vec<Bytes> {
    type Output = Vec<crate::Result>;

    fn into_run(self, connected: Connected) -> Run<Self::Output> {
        let photos: Vec<_> = self.into_iter().map(Photo::from).collect();
        photos.into_run(connected)
    }
}

impl sealed::Sealed for Media {
    type Output = ();

    fn into_run(self, connected: Connected) -> Run {
        let Connected {
            client,
            pop,
            pipeline,
        } = connected;
        Run::new(pipeline, |report, end_if_closed| {
            play_media(client, pop, self, report, end_if_closed, Arc::default())
        })
    }
}

impl sealed::Sealed for &str {
    type Output = ();

    fn into_run(self, connected: Connected) -> Run {
        let media = Media::url(self);
        media.into_run(connected)
    }
}

impl sealed::Sealed for String {
    type Output = ();

    fn into_run(self, connected: Connected) -> Run {
        let media = Media::url(self);
        media.into_run(connected)
    }
}

impl sealed::Sealed for &Path {
    type Output = ();

    fn into_run(self, connected: Connected) -> Run {
        let media = Media::path_or_address(self);
        media.into_run(connected)
    }
}

impl sealed::Sealed for PathBuf {
    type Output = ();

    fn into_run(self, connected: Connected) -> Run {
        let media = Media::path_or_address(&self);
        media.into_run(connected)
    }
}

#[cfg(test)]
mod tests {
    use std::future::pending;
    use std::time::Duration;

    use futures_util::{FutureExt, StreamExt};
    use tokio::runtime::{Builder, Runtime};
    use tokio::time::sleep;

    use super::Run;
    use crate::{Error, ErrorCode};

    // A task lets go of its report sender before it counts as finished.
    #[tokio::test(start_paused = true)]
    async fn a_stream_does_not_end_before_the_runs_outcome_is_known() {
        let run: Run = Run::new(None, |report, _| async move {
            drop(report);
            sleep(Duration::from_secs(1)).await;
            Err(Error::own(ErrorCode::SourceFailed))
        });

        let events: Vec<_> = run.collect().await;

        let failure = events.into_iter().find_map(Result::err);
        let code = failure.map(|failure| failure.code);
        assert_eq!(code, Some(ErrorCode::SourceFailed));
    }

    async fn panicking() -> Result<(), Error> {
        panic!("a bug in the run")
    }

    #[tokio::test]
    #[should_panic(expected = "a bug in the run")]
    async fn a_panic_in_a_run_reaches_the_app() {
        let mut run: Run = Run::new(None, |_, _| panicking());

        run.next().await;
    }

    fn runtime() -> Runtime {
        Builder::new_current_thread().build().unwrap()
    }

    #[test]
    fn a_run_whose_runtime_shut_down_fails_with_connection_failed() {
        let mut run: Run = Run::new(None, |_, _| pending());
        let first_runtime = runtime();
        let first = first_runtime.block_on(async { run.next().now_or_never() });
        drop(first_runtime);

        let last = runtime().block_on(run.next());

        assert!(first.is_none(), "{first:?}");
        let code = last.and_then(Result::err).map(|failure| failure.code);
        assert_eq!(code, Some(ErrorCode::ConnectionFailed));
    }
}
