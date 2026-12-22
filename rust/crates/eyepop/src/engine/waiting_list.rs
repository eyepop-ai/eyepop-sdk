use std::time::Duration;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Standing {
    Newcomer,
    /// The server held it before and refused it in this connect, so it stays ahead of those that waited before.
    Returned,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Waiter {
    pub id: String,
    pub since: Duration,
    pub standing: Standing,
}

/// The sources the server had no room for, first in, first out.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(crate) struct WaitingList {
    pub waiters: Vec<Waiter>,
    /// The head, sent and not yet answered.
    pub probe: Option<String>,
    /// Refusals since the head was last accepted.
    pub attempt: u32,
}

impl WaitingList {
    pub fn len(&self) -> usize {
        self.waiters.len()
    }

    pub fn is_empty(&self) -> bool {
        self.waiters.is_empty()
    }

    pub fn contains(&self, id: &str) -> bool {
        self.waiters.iter().any(|waiter| waiter.id == id)
    }

    pub fn is_probe(&self, id: &str) -> bool {
        self.probe.as_deref() == Some(id)
    }

    /// Whether it waits unsent. Only the head is on the wire, so no answer of the server can be about this source.
    pub fn holds_back(&self, id: &str) -> bool {
        self.contains(id) && !self.is_probe(id)
    }

    /// Adds the source and returns its place, where 1 is the head.
    pub fn join(&mut self, id: &str, standing: Standing, now: Duration) -> usize {
        let ahead = match standing {
            Standing::Newcomer => self.waiters.len(),
            Standing::Returned => self
                .waiters
                .iter()
                .filter(|waiter| waiter.standing == Standing::Returned)
                .count(),
        };
        let waiter = Waiter {
            id: id.to_string(),
            since: now,
            standing,
        };
        self.waiters.insert(ahead, waiter);
        ahead.saturating_add(1)
    }

    pub fn remove(&mut self, id: &str) {
        self.waiters.retain(|waiter| waiter.id != id);
        if self.is_probe(id) {
            self.probe = None;
        }
        if self.waiters.is_empty() {
            self.attempt = 0;
        }
    }

    /// The server took the head: the others start their wait again.
    pub fn head_accepted(&mut self, now: Duration) {
        if let Some(head) = self.probe.take() {
            self.waiters.retain(|waiter| waiter.id != head);
        }
        for waiter in &mut self.waiters {
            waiter.since = now;
        }
        self.attempt = 0;
    }

    pub fn socket_opened(&mut self) {
        for waiter in &mut self.waiters {
            waiter.standing = Standing::Newcomer;
        }
        self.attempt = 0;
    }
}
