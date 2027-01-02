use std::sync::{Arc, Mutex, MutexGuard, PoisonError};

use tokio::sync::OnceCell;
use tokio::time::{Instant, sleep_until};

use crate::open_source::TryTime;
use crate::retry::wait_before_next_try;
use crate::socket::Socket;
use crate::{Client, Error, PopInput};

type Opening = Arc<OnceCell<Result<Socket, Error>>>;

/// The one socket the photos of a run share, with its Pop set. One that failed or closed is
/// replaced by the next photo that asks, and all that ask while it opens share how it went. After
/// a failure the next one opens only after a wait, as long as EyePop asked for, however many ask.
pub(crate) struct SharedSocket {
    client: Client,
    pop: PopInput,
    openings: Mutex<Openings>,
}

#[derive(Default)]
struct Openings {
    current: Opening,
    failures: u32,
    not_before: Option<Instant>,
}

impl SharedSocket {
    pub(crate) fn new(client: Client, pop: PopInput) -> Self {
        Self {
            client,
            pop,
            openings: Mutex::default(),
        }
    }

    /// The wait a refused opening asked for is no part of the try.
    pub(crate) async fn socket(&self, try_time: &mut TryTime) -> Result<Socket, Error> {
        let not_before = self.openings().not_before;
        if let Some(not_before) = not_before {
            sleep_until(not_before).await;
        }
        let opening = self.current_opening();
        let opened = async { opening.get_or_init(|| self.open()).await.clone() };
        try_time.wait_for(opened).await
    }

    async fn open(&self) -> Result<Socket, Error> {
        let opened = self.client.open_pipeline(&self.pop).await;
        let random = self.client.service().map(|service| service.random);
        let mut openings = self.openings();
        match (&opened, random) {
            (Err(failure), Ok(random)) => {
                let share = random();
                let wait = wait_before_next_try(openings.failures, share, failure.retry_after());
                openings.not_before = Some(Instant::now() + wait);
                openings.failures = openings.failures.saturating_add(1);
            }
            _ => {
                openings.not_before = None;
                openings.failures = 0;
            }
        }
        opened
    }

    fn current_opening(&self) -> Opening {
        let mut openings = self.openings();
        let is_over = match openings.current.get() {
            Some(Ok(socket)) => socket.is_closed(),
            Some(Err(_)) => true,
            None => false,
        };
        if is_over {
            openings.current = Opening::default();
        }
        openings.current.clone()
    }

    fn openings(&self) -> MutexGuard<'_, Openings> {
        self.openings.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;
    use std::time::Duration;

    use tokio::time::Instant;

    use super::SharedSocket;
    use crate::client::{Client, Dependencies};
    use crate::open_source::TryTime;
    use crate::socket::Socket;
    use crate::socket_opening::Opened;
    use crate::{Config, Error, ErrorCode, PopInput};

    /// A client whose every socket is refused with a wait of 5 seconds, by a JWT that needs no
    /// exchange.
    fn refused_client() -> Client {
        let jwt = "header.eyJodHRwczovL2lkZW50LmV5ZXBvcC5haS9hY2NvdW50LXV1aWQiOiJhIn0.signature";
        let config = Config {
            jwt: Some(jwt.to_owned()),
            ..Config::default()
        };
        let dependencies = Dependencies {
            environment: |_: &str| None,
            execute: Arc::new(|_, _| unreachable!("no request in this test")),
            open_web_socket: Arc::new(|_, _| {
                let response = tokio_tungstenite::tungstenite::http::Response::builder()
                    .status(503)
                    .header("retry-after", 5);
                let response = response.body("").unwrap();
                Box::pin(async move { Ok(Opened::Refused(response.into())) })
            }),
            open_file: Arc::new(|_| unreachable!("no file in this test")),
            random: Arc::new(|| 0.5),
        };
        Client::with_dependencies(config, dependencies)
    }

    async fn socket_within_a_second(shared_socket: &SharedSocket) -> Result<Socket, Error> {
        let mut try_time = TryTime(Duration::from_secs(1));
        shared_socket.socket(&mut try_time).await
    }

    #[tokio::test(start_paused = true)]
    async fn after_a_refused_opening_the_next_waits_as_long_as_eyepop_asked() {
        let shared_socket = SharedSocket::new(refused_client(), PopInput::from("eyepop.person"));
        let started_at = Instant::now();

        let first = socket_within_a_second(&shared_socket).await;
        let second = socket_within_a_second(&shared_socket).await;

        let codes = [first, second].map(|opened| opened.err().map(|failure| failure.code));
        let refused = Some(ErrorCode::Overloaded);
        assert_eq!(codes, [refused.clone(), refused]);
        assert_eq!(started_at.elapsed(), Duration::from_secs(5));
    }
}
