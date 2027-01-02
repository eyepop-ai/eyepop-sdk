use std::future::pending;

use futures_util::future::try_join_all;
use tokio::sync::{mpsc, oneshot, watch};

use crate::media_run::play_media;
use crate::photo_answer::{PhotoAnswer, failed_result};
use crate::photo_sender::PhotoSender;
use crate::playback::{Playback, end_of};
use crate::run_event::Report;
use crate::{
    Client, Error, ErrorCode, Media, Photo, PopInput, RunEnd, RunEndReason, RunEvent, Source,
};

/// Runs every source at once: the photos over the one socket they share, and each media over a
/// connection of its own. A photo's events and the list's end go to `kept`, which never makes a
/// photo wait for the app. `listed` takes the results of the photos, in their order.
pub(crate) async fn play_list(
    client: Client,
    pop: PopInput,
    sources: Vec<Source>,
    report: Report,
    kept: Report,
    end_if_closed: watch::Sender<RunEnd>,
    listed: Option<oneshot::Sender<Vec<crate::Result>>>,
) -> Result<(), Error> {
    client.service()?;
    let mut photos = Vec::new();
    let mut media_sources = Vec::new();
    for (index, source) in sources.into_iter().enumerate() {
        match source {
            Source::Photo(photo) => photos.push((index, *photo)),
            Source::Media(media) => media_sources.push((index, *media)),
        }
    }
    let list = List {
        report: &report,
        kept: &kept,
        tally: &end_if_closed,
        progress: ListProgress::default(),
    };
    let sender = PhotoSender::new(client.clone(), pop.clone());
    let photos_playing = async {
        let items = photos
            .iter()
            .map(|(index, photo)| photo_item(&list, &sender, *index, photo));
        let results = try_join_all(items).await;
        // The photos' socket closes now, however long a camera plays on.
        drop(sender);
        results
    };
    let media_items = media_sources
        .into_iter()
        .map(|(index, media)| media_item(&list, &client, &pop, index, media));
    let media_playing = try_join_all(media_items);
    let (results, media_ends) = tokio::try_join!(photos_playing, media_playing)?;
    let photo_units = results.iter().map(|result| result.compute_units);
    let media_units = media_ends.iter().map(|end| end.compute_units);
    let dropped_frames = media_ends
        .iter()
        .filter_map(|end| end.dropped_frames)
        .reduce(|sum, count| sum + count);
    let run_end = RunEnd {
        compute_units: photo_units.chain(media_units).sum(),
        reason: RunEndReason::Eos,
        dropped_frames,
    };
    if let Some(listed) = listed {
        let _ = listed.send(results);
    }
    let _ = kept.try_send(RunEvent::End(run_end));
    Ok(())
}

/// What the items of a list share.
struct List<'a> {
    report: &'a Report,
    kept: &'a Report,
    tally: &'a watch::Sender<RunEnd>,
    progress: ListProgress,
}

#[derive(Default)]
struct Progress {
    has_worked: bool,
    stopped_by: Option<Error>,
}

/// A failure that every item would meet ends a list that has no result yet. Once it has one, the
/// failure only stops what is not finished, so that the app keeps what it paid for.
#[derive(Default)]
struct ListProgress(watch::Sender<Progress>);

impl ListProgress {
    fn item_worked(&self) {
        self.0.send_if_modified(|progress| {
            progress.has_worked = true;
            false
        });
    }

    /// Gives the error for the item's result, or else the failure of the whole list.
    fn item_failure(&self, failure: Error) -> Result<Error, Error> {
        if !fails_every_item(&failure.code) {
            return Ok(failure);
        }
        let mut stopped_by = None;
        self.0.send_if_modified(|progress| {
            if !progress.has_worked {
                return false;
            }
            let first_failure = progress.stopped_by.get_or_insert_with(|| failure.clone());
            stopped_by = Some(first_failure.clone());
            true
        });
        stopped_by.ok_or(failure)
    }

    /// Drops `playing` once the list is stopped, and gives what stopped it.
    async fn until_stopped<Output>(
        &self,
        playing: impl Future<Output = Result<Output, Error>>,
    ) -> Result<Output, Error> {
        let mut progress = self.0.subscribe();
        let stopping = async {
            let stopped = progress.wait_for(|progress| progress.stopped_by.is_some());
            let stopped_by = stopped
                .await
                .ok()
                .and_then(|latest| latest.stopped_by.clone());
            match stopped_by {
                Some(failure) => failure,
                None => pending().await,
            }
        };
        tokio::select! {
            // A stopped item must not be polled again: it would send its own doomed request.
            biased;
            failure = stopping => Err(failure),
            outcome = playing => outcome,
        }
    }
}

async fn photo_item(
    list: &List<'_>,
    sender: &PhotoSender,
    index: usize,
    photo: &Photo,
) -> Result<crate::Result, Error> {
    let mut answer = PhotoAnswer::default();
    let sending = sender.send(photo, list.kept, &mut answer);
    let result = match list.progress.until_stopped(sending).await {
        Ok(result) => {
            list.progress.item_worked();
            result
        }
        Err(failure) => {
            let item_failure = list.progress.item_failure(failure)?;
            let source = Source::Photo(Box::new(photo.clone()));
            answer.failed_result(source, item_failure)
        }
    };
    let result = at_place(index, result);
    // No await lies between counting a result and handing it on, so a closing pipeline cannot
    // part the two. `kept` is never full.
    list.tally
        .send_modify(|run_end| run_end.compute_units += result.compute_units);
    let _ = list.kept.try_send(RunEvent::Result(result.clone()));
    Ok(result)
}

#[derive(Default)]
struct Told {
    has_result: bool,
    media_id: Option<String>,
}

/// Plays one media as a run of its own would, but for its end, which the list's end sums up. A
/// failed one's result goes to `kept`, as a photo's does.
async fn media_item(
    list: &List<'_>,
    client: &Client,
    pop: &PopInput,
    index: usize,
    media: Media,
) -> Result<RunEnd, Error> {
    let (item_report, item_events) = mpsc::channel(1);
    let nothing_played = end_of(&Playback::new());
    let (item_end, latest_end) = watch::channel(nothing_played);
    let playing = play_media(
        client.clone(),
        pop.clone(),
        media.clone(),
        item_report,
        item_end,
    );
    let playing = list.progress.until_stopped(playing);
    let telling = pass_on(item_events, index, list);
    let counting = count_into(latest_end, list.tally);
    let (outcome, told, run_end) = tokio::join!(playing, telling, counting);
    let failure = match outcome {
        Ok(())
            if matches!(
                run_end.reason,
                RunEndReason::Preempted | RunEndReason::Stopped
            ) && !told.has_result =>
        {
            Error::own(ErrorCode::Stopped)
        }
        Ok(()) => return Ok(run_end),
        Err(failure) => list.progress.item_failure(failure)?,
    };
    let source = Source::Media(Box::new(media));
    let failed = failed_result(source, run_end.compute_units, told.media_id, failure);
    let placed = at_place(index, failed);
    let _ = list.kept.try_send(RunEvent::Result(placed));
    Ok(run_end)
}

async fn pass_on(mut item_events: mpsc::Receiver<RunEvent>, index: usize, list: &List<'_>) -> Told {
    let mut told = Told::default();
    while let Some(mut event) = item_events.recv().await {
        match &mut event {
            RunEvent::End(_) => continue,
            RunEvent::Result(result) => {
                result.index = Some(index);
                told.has_result = true;
                list.progress.item_worked();
            }
            RunEvent::Status(status) => {
                told.media_id = status.media_id.clone().or(told.media_id);
            }
        }
        let _ = list.report.send(event).await;
    }
    told
}

/// Keeps the list's end up to date with one media's, for a pipeline that closes mid-list. Gives
/// the media's last.
async fn count_into(
    mut latest_end: watch::Receiver<RunEnd>,
    tally: &watch::Sender<RunEnd>,
) -> RunEnd {
    let mut counted = end_of(&Playback::new());
    loop {
        let has_more = latest_end.changed().await.is_ok();
        let latest = latest_end.borrow_and_update().clone();
        tally.send_modify(|total| {
            total.compute_units += latest.compute_units - counted.compute_units;
            if let Some(frames) = latest.dropped_frames {
                let newly_dropped = frames - counted.dropped_frames.unwrap_or_default();
                total.dropped_frames =
                    Some(total.dropped_frames.unwrap_or_default() + newly_dropped);
            }
        });
        counted = latest;
        if !has_more {
            return counted;
        }
    }
}

fn at_place(index: usize, result: crate::Result) -> crate::Result {
    crate::Result {
        index: Some(index),
        ..result
    }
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
