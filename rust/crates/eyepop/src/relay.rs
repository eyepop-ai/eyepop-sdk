use tokio::sync::{Semaphore, mpsc};

use crate::run_event::Report;

/// Plays with a report that never makes it wait, and hands the events on as fast as the app takes
/// them. Photos share a socket and have a limited try, so the app must hold none of them back.
pub(crate) async fn relayed<Output, Playing: Future<Output = Output>>(
    report: &Report,
    play: impl FnOnce(Report) -> Playing,
) -> Output {
    let (never_full, mut waiting) = mpsc::channel(Semaphore::MAX_PERMITS);
    let playing = play(never_full);
    let relaying = async {
        while let Some(event) = waiting.recv().await {
            let _ = report.send(event).await;
        }
    };
    let (output, ()) = tokio::join!(playing, relaying);
    output
}
