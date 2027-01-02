use futures_util::future::try_join_all;
use tokio::sync::{oneshot, watch};

use crate::photo_answer::PhotoAnswer;
use crate::photo_sender::PhotoSender;
use crate::relay::relayed;
use crate::run_event::Report;
use crate::{Client, Error, ErrorCode, Photo, PopInput, RunEnd, RunEndReason, RunEvent, Source};

/// One result for each photo, in the order given, over one socket.
pub(crate) async fn play_photos(
    client: Client,
    pop: PopInput,
    photos: Vec<Photo>,
    report: Report,
    end_if_closed: watch::Sender<RunEnd>,
    listed: oneshot::Sender<Vec<crate::Result>>,
) -> Result<(), Error> {
    client.service()?;
    let tally = &end_if_closed;
    let results = relayed(&report, |events| async move {
        let sender = PhotoSender::new(client, pop);
        let items = photos
            .iter()
            .map(|photo| photo_item(&sender, photo, &events, tally));
        try_join_all(items).await
    })
    .await?;
    let compute_units = results.iter().map(|result| result.compute_units).sum();
    let run_end = RunEnd {
        compute_units,
        reason: RunEndReason::Eos,
        dropped_frames: None,
    };
    let _ = listed.send(results);
    let _ = report.send(RunEvent::End(run_end)).await;
    Ok(())
}

/// A photo's failure stays with its result, unless no photo of the list could work.
async fn photo_item(
    sender: &PhotoSender,
    photo: &Photo,
    events: &Report,
    tally: &watch::Sender<RunEnd>,
) -> Result<crate::Result, Error> {
    let mut answer = PhotoAnswer::default();
    let result = match sender.send(photo, events, &mut answer).await {
        Ok(result) => result,
        Err(failure) if !fails_every_item(&failure.code) => {
            let source = Source::Photo(Box::new(photo.clone()));
            answer.failed_result(source, failure)
        }
        Err(failure) => return Err(failure),
    };
    tally.send_modify(|run_end| run_end.compute_units += result.compute_units);
    let _ = events.send(RunEvent::Result(result.clone())).await;
    Ok(result)
}

fn fails_every_item(code: &ErrorCode) -> bool {
    matches!(
        code,
        ErrorCode::MissingApiKey
            | ErrorCode::PipelineClosed
            | ErrorCode::Unauthorized
            | ErrorCode::Forbidden
            | ErrorCode::AccountRequired
            | ErrorCode::OriginNotAllowed
            | ErrorCode::InvalidPop
            | ErrorCode::UnsupportedPop
            | ErrorCode::AbilityUnavailable
    )
}
