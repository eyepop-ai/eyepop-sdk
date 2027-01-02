use std::sync::Arc;
use std::time::Duration;

use tokio::time::{Instant, sleep, timeout};

use crate::{Error, ErrorCode};

const FIRST_WAIT_UP_TO: Duration = Duration::from_secs(1);
const LONGEST_WAIT: Duration = Duration::from_secs(30);
const LONGEST_NOT_YET_AVAILABLE: Duration = Duration::from_secs(30);

pub(crate) type Random = Arc<dyn Fn() -> f64 + Send + Sync>;

pub(crate) async fn retrying<Answer, Trying>(
    deadline: Duration,
    random: &Random,
    attempt: impl Fn() -> Trying,
) -> Result<Answer, Error>
where
    Trying: Future<Output = Result<Answer, Error>>,
{
    let started_at = Instant::now();
    let mut failures = 0_u32;
    loop {
        let outcome = attempt().await;
        let failure = match outcome {
            Err(failure) if is_temporary(&failure.code) => failure,
            final_outcome => return final_outcome,
        };
        let share = random();
        let wait = wait_before_next_try(failures, share, failure.retry_after());
        let longest = longest_trying(&failure.code, deadline);
        if started_at.elapsed() + wait > longest {
            return Err(failure);
        }
        sleep(wait).await;
        failures = failures.saturating_add(1);
    }
}

pub(crate) async fn try_once<Answer>(
    try_timeout: Duration,
    trying: impl Future<Output = Result<Answer, Error>>,
) -> Result<Answer, Error> {
    let timed_out = |elapsed| Error::own(ErrorCode::TimedOut).caused_by(elapsed);
    timeout(try_timeout, trying).await.map_err(timed_out)?
}

fn wait_before_next_try(failures: u32, share: f64, retry_after: Duration) -> Duration {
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
    use std::sync::Arc;
    use std::time::Duration;

    use tokio::time::Instant;

    use super::{Random, is_temporary, retrying, wait_before_next_try};
    use crate::{Error, ErrorCode};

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
    async fn a_moment_not_recorded_yet_is_tried_for_30_seconds_at_most() {
        let random: Random = Arc::new(|| 0.5);
        let not_yet_available = || async {
            let failure = Error::own(ErrorCode::MediaNotYetAvailable);
            Err::<(), _>(failure)
        };
        let deadline = Duration::from_secs(900);
        let started_at = Instant::now();

        let outcome = retrying(deadline, &random, not_yet_available).await;

        let tried_for = started_at.elapsed();
        assert!(outcome.is_err());
        assert!(tried_for <= Duration::from_secs(31), "{tried_for:?}");
    }
}
