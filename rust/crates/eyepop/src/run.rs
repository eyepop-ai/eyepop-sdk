use std::future::IntoFuture;
use std::marker::PhantomData;
use std::panic::resume_unwind;
use std::path::{Path, PathBuf};
use std::pin::Pin;
use std::task::{Context, Poll};

use bytes::Bytes;
use futures_core::Stream;
use futures_util::StreamExt;
use tokio::sync::mpsc;
use tokio::task::JoinSet;

use crate::http::BoxFuture;
use crate::media_run::play_media;
use crate::{Client, Error, ErrorCode, Media, Photo, PopInput, RunEnd, RunEndReason, RunEvent};

#[must_use = "a run does nothing until it is awaited or its stream is read"]
pub struct Run<Output = ()> {
    playing: Option<BoxFuture<Result<(), Error>>>,
    reported: mpsc::Receiver<RunEvent>,
    failure: Option<Error>,
    output: PhantomData<fn() -> Output>,
}

impl<Output> Run<Output> {
    fn new<Playing>(play: impl FnOnce(mpsc::Sender<RunEvent>) -> Playing) -> Self
    where
        Playing: Future<Output = Result<(), Error>> + Send + 'static,
    {
        let (report, reported) = mpsc::channel(1);
        let playing: BoxFuture<_> = Box::pin(on_its_own(play(report)));
        Self {
            playing: Some(playing),
            reported,
            failure: None,
            output: PhantomData,
        }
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
                if let RunEvent::Result(result) = event? {
                    return Ok(result);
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
        Run::new(|report| async move {
            let result = client.send_photo(pop, self, &report).await?;
            let run_end = RunEnd {
                compute_units: result.compute_units,
                reason: RunEndReason::Eos,
                dropped_frames: None,
            };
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
        Run::new(|report| play_media(client, pop, self, report))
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
        let run: Run = Run::new(|report| async move {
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
        let mut run: Run = Run::new(|_| panicking());

        run.next().await;
    }

    fn runtime() -> Runtime {
        Builder::new_current_thread().build().unwrap()
    }

    #[test]
    fn a_run_whose_runtime_shut_down_fails_with_connection_failed() {
        let mut run: Run = Run::new(|_| pending());
        let first_runtime = runtime();
        let first = first_runtime.block_on(async { run.next().now_or_never() });
        drop(first_runtime);

        let last = runtime().block_on(run.next());

        assert!(first.is_none(), "{first:?}");
        let code = last.and_then(Result::err).map(|failure| failure.code);
        assert_eq!(code, Some(ErrorCode::ConnectionFailed));
    }
}
