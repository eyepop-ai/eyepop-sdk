use std::future::IntoFuture;

use bytes::Bytes;

use crate::http::BoxFuture;
use crate::{Client, Error, Photo, Pop};

/// A run of a source. Nothing starts until it is awaited.
#[must_use = "a run does nothing until it is awaited"]
pub struct Run<Output> {
    playing: BoxFuture<Result<Output, Error>>,
}

impl IntoFuture for Run<crate::Result> {
    type Output = Result<crate::Result, Error>;
    type IntoFuture = BoxFuture<Self::Output>;

    fn into_future(self) -> Self::IntoFuture {
        self.playing
    }
}

/// What [`Client::run`] takes as a source. Only the SDK implements it.
pub trait IntoRun: sealed::Sealed {}

impl<Given: sealed::Sealed> IntoRun for Given {}

pub(crate) mod sealed {
    use super::Run;
    use crate::{Client, Pop};

    pub trait Sealed {
        type Output;

        fn into_run(self, client: Client, pop: Pop) -> Run<Self::Output>;
    }
}

impl sealed::Sealed for Photo {
    type Output = crate::Result;

    fn into_run(self, client: Client, pop: Pop) -> Run<Self::Output> {
        let sending = async move { client.send_photo(pop, self).await };
        let playing = Box::pin(sending);
        Run { playing }
    }
}

impl sealed::Sealed for Vec<u8> {
    type Output = crate::Result;

    fn into_run(self, client: Client, pop: Pop) -> Run<Self::Output> {
        let photo = Photo::from(self);
        photo.into_run(client, pop)
    }
}

impl sealed::Sealed for Bytes {
    type Output = crate::Result;

    fn into_run(self, client: Client, pop: Pop) -> Run<Self::Output> {
        let photo = Photo::from(self);
        photo.into_run(client, pop)
    }
}
