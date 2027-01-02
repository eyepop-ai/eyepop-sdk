use tokio::sync::{Semaphore, mpsc};

use crate::run_event::Report;

/// Plays with a report that never makes it wait, and hands the events on as fast as the app takes
/// them. What plays may be dropped while events still wait here, and they still arrive.
pub(crate) async fn relayed<Output, Playing: Future<Output = Output>>(
    report: &Report,
    play: impl FnOnce(Report) -> Playing,
) -> Output {
    let (kept, mut waiting) = mpsc::channel(Semaphore::MAX_PERMITS);
    let playing = play(kept);
    let relaying = async {
        while let Some(event) = waiting.recv().await {
            let _ = report.send(event).await;
        }
    };
    let (output, ()) = tokio::join!(playing, relaying);
    output
}
