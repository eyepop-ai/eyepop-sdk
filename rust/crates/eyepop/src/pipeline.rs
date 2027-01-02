use std::fmt;
use std::sync::{Mutex, PoisonError};

use crate::run::Closer;
use crate::{Client, IntoRun, PopInput, Run};

pub struct Pipeline {
    client: Client,
    pop: PopInput,
    runs: Mutex<Vec<Closer>>,
}

impl Pipeline {
    pub(crate) fn new(client: Client, pop: PopInput) -> Self {
        let runs = Mutex::default();
        Self { client, pop, runs }
    }

    pub fn run<Given: IntoRun>(&self, source: Given) -> Run<Given::Output> {
        let pop = self.pop.clone();
        let run = self.client.run(pop, source);
        let mut runs = self.runs.lock().unwrap_or_else(PoisonError::into_inner);
        runs.retain(Closer::has_a_run);
        runs.push(run.closer());
        run
    }
}

impl Drop for Pipeline {
    fn drop(&mut self) {
        let runs = self.runs.get_mut().unwrap_or_else(PoisonError::into_inner);
        runs.iter().for_each(Closer::close);
    }
}

impl fmt::Debug for Pipeline {
    fn fmt(&self, formatter: &mut fmt::Formatter) -> fmt::Result {
        formatter.debug_struct("Pipeline").finish_non_exhaustive()
    }
}
