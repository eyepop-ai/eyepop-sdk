use std::sync::Arc;
use std::time::Duration;

use tokio::time::{Instant, sleep, timeout_at};

use crate::run_event::{Report, Status};
use crate::{Error, ErrorCode, RunEvent, StatusState};

const FIRST_WAIT_UP_TO: Duration = Duration::from_secs(1);
const LONGEST_WAIT: Duration = Duration::from_secs(30);
const LONGEST_NOT_YET_AVAILABLE: Duration = Duration::from_secs(30);

pub(crate) type Random = Arc<dyn Fn() -> f64 + Send + Sync>;

pub(crate) async fn retrying<Answer, Trying>(
    deadline: Duration,
    random: &Random,
    report: Option<&Report>,
    attempt: impl Fn() -> Trying,
) -> Result<Answer, Error>
where
    Trying: Future<Output = Result<Answer, Error>>,
{
    let mut tries = Tries::within(deadline);
    loop {
        match attempt().await {
            Ok(answer) => return Ok(answer),
            Err(failure) => tries.wait_after(failure, random, report).await?,
        }
    }
}

/// The failed tries of one thing, which set how long to wait before the next one.
pub(crate) struct Tries {
    deadline: Duration,
    started_at: Instant,
    failures: u32,
}

impl Tries {
    pub(crate) fn within(deadline: Duration) -> Self {
        Self {
            deadline,
            started_at: Instant::now(),
            failures: 0,
        }
    }

    /// Time the thing waited in line, which is no time spent trying it.
    pub(crate) fn leave_out(&mut self, waited: Duration) {
        self.started_at += waited;
    }

    /// Waits, reporting `retrying` where a run listens, or gives the failure back when there is no
    /// next try.
    pub(crate) async fn wait_after(
        &mut self,
        failure: Error,
        random: &Random,
        report: Option<&Report>,
    ) -> Result<(), Error> {
        if !is_temporary(&failure.code) {
            return Err(failure);
        }
        let share = random();
        let wait = wait_before_next_try(self.failures, share, failure.retry_after());
        let longest = longest_trying(&failure.code, self.deadline);
        if self.started_at.elapsed() + wait > longest {
            return Err(failure);
        }
        let waiting = sleep(wait);
        if let Some(report) = report {
            let retrying = Status {
                error: Some(failure.clone()),
                retry_in: Some(wait),
                ..Status::of(StatusState::Retrying)
            };
            let _ = report.send(RunEvent::Status(retrying)).await;
        }
        waiting.await;
        // A slow reader can hold the status back until the deadline has passed.
        if self.started_at.elapsed() > longest {
            return Err(failure);
        }
        self.failures = self.failures.saturating_add(1);
        Ok(())
    }
}

pub(crate) async fn try_once<Answer>(
    try_timeout: Duration,
    trying: impl Future<Output = Result<Answer, Error>>,
) -> Result<Answer, Error> {
    let try_ends_at = Instant::now() + try_timeout;
    try_until(try_ends_at, trying).await
}

/// An answer that is there when polled wins, even when the try's time ran out before.
pub(crate) async fn try_until<Answer>(
    try_ends_at: Instant,
    trying: impl Future<Output = Result<Answer, Error>>,
) -> Result<Answer, Error> {
    let timed_out = |elapsed| Error::own(ErrorCode::TimedOut).caused_by(elapsed);
    timeout_at(try_ends_at, trying).await.map_err(timed_out)?
}

pub(crate) fn wait_before_next_try(failures: u32, share: f64, retry_after: Duration) -> Duration {
    let doublings = 2_u32.saturating_pow(failures);
    let doubled = FIRST_WAIT_UP_TO.saturating_mul(doublings);
    let up_to = doubled.min(LONGEST_WAIT);
    up_to.mul_f64(share).max(retry_after)
}

fn longest_trying(code: &ErrorCode, deadline: Duration) -> Duration {
    match code {
        ErrorCode::MediaNotYetAvailable => deadline.min(LONGEST_NOT_YET_AVAILABLE),
        _ => deadline,
    }
}

fn is_temporary(code: &ErrorCode) -> bool {
    matches!(
        code,
        ErrorCode::ConnectionFailed
            | ErrorCode::TimedOut
            | ErrorCode::RateLimited
            | ErrorCode::QueueFull
            | ErrorCode::InternalError
            | ErrorCode::Overloaded
            | ErrorCode::ShuttingDown
            | ErrorCode::PipelineStartFailed
            | ErrorCode::PipelineStopped
            | ErrorCode::SourceTimeout
            | ErrorCode::AssetUnavailable
            | ErrorCode::DatasetUnavailable
            | ErrorCode::MediaNotYetAvailable
            | ErrorCode::MediaCacheUnreachable
            | ErrorCode::ExtractionFailed
            | ErrorCode::SegmentBusy
            | ErrorCode::DiskFull
    )
}

#[cfg(test)]
mod tests {
    use std::cell::Cell;
    use std::sync::Arc;
    use std::time::Duration;

    use tokio::sync::mpsc;
    use tokio::time::{Instant, sleep};

    use super::{Random, is_temporary, retrying, wait_before_next_try};
    use crate::run_event::Status;
    use crate::{Error, ErrorCode, RunEvent, StatusState};

    #[test]
    fn every_failure_that_passes_is_tried_again() {
        let passing = [
            "connection_failed",
            "timed_out",
            "rate_limited",
            "queue_full",
            "internal_error",
            "overloaded",
            "shutting_down",
            "pipeline_start_failed",
            "pipeline_stopped",
            "source_timeout",
            "asset_unavailable",
            "dataset_unavailable",
            "media_not_yet_available",
            "media_cache_unreachable",
            "extraction_failed",
            "segment_busy",
            "disk_full",
        ];
        let is_given_up = |wire_name: &&str| !is_temporary(&ErrorCode::from(*wire_name));

        let given_up: Vec<_> = passing.into_iter().filter(is_given_up).collect();

        assert_eq!(given_up, Vec::<&str>::new());
    }

    #[test]
    fn each_wait_is_random_up_to_a_doubling_limit_of_30_seconds() {
        let wait_after = |failures| wait_before_next_try(failures, 0.5, Duration::ZERO);

        let waits = [0, 1, 2, 3, 4, 5, 40].map(wait_after);

        let seconds = waits.map(|wait| wait.as_secs_f64());
        assert_eq!(seconds, [0.5, 1.0, 2.0, 4.0, 8.0, 15.0, 15.0]);
    }

    #[tokio::test(start_paused = true)]
    async fn a_slow_reader_cannot_push_the_next_try_past_the_deadline() {
        let random: Random = Arc::new(|| 0.5);
        let tries = Cell::new(0);
        let unreachable = || async {
            tries.set(tries.get() + 1);
            let failure = Error::own(ErrorCode::ConnectionFailed);
            Err::<(), _>(failure)
        };
        let (report, mut reported) = mpsc::channel(1);
        let earlier_status = RunEvent::Status(Status::of(StatusState::Queued));
        report.send(earlier_status).await.unwrap();
        let deadline = Duration::from_secs(10);
        let reading_late = async {
            sleep(Duration::from_secs(60)).await;
            reported.recv().await;
        };
        let trying = retrying(deadline, &random, Some(&report), unreachable);

        let (outcome, ()) = tokio::join!(trying, reading_late);

        assert!(outcome.is_err());
        assert_eq!(tries.get(), 1);
    }

    #[tokio::test(start_paused = true)]
    async fn a_moment_not_recorded_yet_is_tried_for_30_seconds_at_most() {
        let random: Random = Arc::new(|| 0.5);
        let not_yet_available = || async {
            let failure = Error::own(ErrorCode::MediaNotYetAvailable);
            Err::<(), _>(failure)
        };
        let deadline = Duration::from_secs(900);
        let started_at = Instant::now();

        let outcome = retrying(deadline, &random, None, not_yet_available).await;

        let tried_for = started_at.elapsed();
        assert!(outcome.is_err());
        assert!(tried_for <= Duration::from_secs(31), "{tried_for:?}");
    }
}
