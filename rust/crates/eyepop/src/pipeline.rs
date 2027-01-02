use std::fmt;

use tokio::sync::watch;

use crate::run::sealed::Connected;
use crate::{Client, IntoRun, PopInput, Run};

pub struct Pipeline {
    client: Client,
    pop: PopInput,
    // Dropping the sender is what tells the runs that the pipeline is closed.
    open: watch::Sender<()>,
}

impl Pipeline {
    pub(crate) fn new(client: Client, pop: PopInput) -> Self {
        let open = watch::Sender::new(());
        Self { client, pop, open }
    }

    /// Only a run of photos can be awaited. A plain string or path is a video or a livestream, even
    /// `photo.jpg`: for a photo, pass `Photo::file` or `Photo::url`.
    pub fn run<Given: IntoRun>(&self, source: Given) -> Run<Given::Output> {
        let connected = Connected {
            client: self.client.clone(),
            pop: self.pop.clone(),
            pipeline: Some(self.open.subscribe()),
        };
        source.into_run(connected)
    }
}

impl fmt::Debug for Pipeline {
    fn fmt(&self, formatter: &mut fmt::Formatter) -> fmt::Result {
        formatter.debug_struct("Pipeline").finish_non_exhaustive()
    }
}
