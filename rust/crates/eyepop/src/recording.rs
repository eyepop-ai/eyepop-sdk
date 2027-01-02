use std::{fmt, io};

use bytes::Bytes;
use futures_util::stream::try_unfold;
use reqwest::{Response, Url};
use serde::Deserialize;
use serde::de::DeserializeOwned;
use tokio::io::AsyncRead;
use tokio_util::io::StreamReader;

use crate::client::Service;
use crate::frame_options::frame_query;
use crate::http::{answer_of, lost};
use crate::retry::{retrying, try_once};
use crate::{Client, DatasetStatus, Error, ErrorCode, FrameOptions};

#[cfg(test)]
mod tests;

/// Every time of a recording is in nanoseconds, as a prediction's `timestamp`.
#[derive(Clone)]
pub struct Recording {
    client: Client,
    media_id: String,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[non_exhaustive]
pub struct RecordingRange {
    pub start: i64,
    pub end: i64,
}

#[derive(Debug, Clone)]
#[non_exhaustive]
pub struct RecordingFrame {
    /// A JPEG.
    pub image: Bytes,
    pub compute_units: f64,
}

#[non_exhaustive]
pub struct RecordingClip {
    /// An MP4 that arrives while it is read.
    pub video: Box<dyn AsyncRead + Send + Unpin>,
    pub start: i64,
    pub end: i64,
    pub compute_units: f64,
}

impl fmt::Debug for Recording {
    fn fmt(&self, formatter: &mut fmt::Formatter) -> fmt::Result {
        formatter
            .debug_struct("Recording")
            .field("media_id", &self.media_id)
            .finish_non_exhaustive()
    }
}

impl fmt::Debug for RecordingClip {
    fn fmt(&self, formatter: &mut fmt::Formatter) -> fmt::Result {
        formatter
            .debug_struct("RecordingClip")
            .field("start", &self.start)
            .field("end", &self.end)
            .field("compute_units", &self.compute_units)
            .finish_non_exhaustive()
    }
}

#[derive(Deserialize)]
struct RangeAnswer {
    start_ns: i64,
    end_ns: i64,
}

impl Recording {
    pub(crate) fn new(client: Client, media_id: String) -> Self {
        Self { client, media_id }
    }

    pub async fn range(&self) -> Result<RecordingRange, Error> {
        let RangeAnswer { start_ns, end_ns } = self.read("range", None, json_of).await?;
        Ok(RecordingRange {
            start: start_ns,
            end: end_ns,
        })
    }

    pub async fn frame(
        &self,
        timestamp: i64,
        options: FrameOptions,
    ) -> Result<RecordingFrame, Error> {
        let query = frame_query(timestamp, options);
        self.read("frame", Some(&query), frame_of).await
    }

    pub async fn clip(&self, start: i64, end: i64) -> Result<RecordingClip, Error> {
        let query = format!("start={start}&end={end}");
        self.read("clip", Some(&query), clip_of).await
    }

    pub async fn dataset_status(&self) -> Result<DatasetStatus, Error> {
        self.read("dataset", None, json_of).await
    }

    async fn read<Answer, Reading>(
        &self,
        route: &str,
        query: Option<&str>,
        answer_in: impl Fn(Response) -> Reading,
    ) -> Result<Answer, Error>
    where
        Reading: Future<Output = Result<Answer, Error>>,
    {
        let Service {
            settings,
            http,
            tokens,
            random,
        } = self.client.service()?;
        let mut url = media_url(&settings.pipeline_url, &self.media_id, route)?;
        url.set_query(query);
        let get = |token: String| {
            let read_url = url.clone();
            async move { http.get(read_url, &token).await }
        };
        let attempt = || {
            let reading = async {
                let response = tokens.with_token(http, settings, &get).await?;
                answer_in(response).await
            };
            try_once(settings.try_timeout, reading)
        };
        retrying(settings.timeout, random, None, attempt).await
    }
}

fn media_url(pipeline_url: &Url, media_id: &str, route: &str) -> Result<Url, Error> {
    // A URL drops these segments, percent-encoded too, and would read another route.
    if matches!(media_id, "." | "..") {
        let message = "The media id cannot be . or ..".to_owned();
        return Err(Error::new(ErrorCode::InvalidRequest, message));
    }
    let mut url = pipeline_url.clone();
    let no_path = |()| Error::own(ErrorCode::InvalidRequest);
    let mut segments = url.path_segments_mut().map_err(no_path)?;
    segments
        .clear()
        .extend(["api", "v1", "media", media_id, route]);
    drop(segments);
    Ok(url)
}

async fn json_of<Answer: DeserializeOwned>(response: Response) -> Result<Answer, Error> {
    let answer_bytes = response.bytes().await.map_err(lost)?;
    answer_of(&answer_bytes)
}

async fn frame_of(response: Response) -> Result<RecordingFrame, Error> {
    let compute_units = compute_units_of(&response);
    let image = response.bytes().await.map_err(lost)?;
    Ok(RecordingFrame {
        image,
        compute_units,
    })
}

async fn clip_of(response: Response) -> Result<RecordingClip, Error> {
    let start = number_in(&response, "X-Start-Ns");
    let end = number_in(&response, "X-End-Ns");
    let (Some(start), Some(end)) = (start, end) else {
        let no_bounds = Error::own(ErrorCode::UnexpectedAnswer);
        return Err(no_bounds);
    };
    let compute_units = compute_units_of(&response);
    let video = video_of(response);
    Ok(RecordingClip {
        video,
        start,
        end,
        compute_units,
    })
}

fn video_of(response: Response) -> Box<dyn AsyncRead + Send + Unpin> {
    let chunks = try_unfold(response, |mut response| async move {
        let next_chunk = response.chunk().await.map_err(io::Error::other)?;
        Ok::<_, io::Error>(next_chunk.map(|chunk| (chunk, response)))
    });
    let reader = StreamReader::new(Box::pin(chunks));
    Box::new(reader)
}

fn compute_units_of(response: &Response) -> f64 {
    // A frame or a clip that arrived is not lost over a cost that cannot be read.
    let milli_compute_units = number_in(response, "X-Milli-Compute-Units").unwrap_or_default();
    milli_compute_units as f64 / 1000.0
}

fn number_in(response: &Response, header: &str) -> Option<i64> {
    let value = response.headers().get(header)?;
    let text = value.to_str().ok()?;
    text.parse().ok()
}
