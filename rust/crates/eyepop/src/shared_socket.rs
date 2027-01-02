use std::sync::{Arc, Mutex, PoisonError};
use std::time::Duration;

use tokio::sync::OnceCell;
use tokio::time::Instant;

use crate::retry::try_once;
use crate::socket::Socket;
use crate::{Client, Error, PopInput};

/// Keeps openings to ten a second when EyePop names no wait, however many photos ask.
const LEAST_BETWEEN_OPENINGS: Duration = Duration::from_millis(100);

type Opening = Arc<OnceCell<Result<Socket, Refusal>>>;

#[derive(Clone)]
struct Refusal {
    failure: Error,
    not_before: Instant,
}

/// The one socket the photos of a run share, with its Pop set. One that closed is replaced by the
/// next photo that asks, and all that ask while it opens share how it went. The opening has a
/// try's time of its own: were a photo's limit to cut it off, each one waiting would start it again
/// as its own limit ran out. A refused opening is not tried again before EyePop allows: whoever asks sooner gets the same failure at once, with
/// the wait that remains, so that no photo counts one opening twice.
pub(crate) struct SharedSocket {
    client: Client,
    pop: PopInput,
    opening: Mutex<Opening>,
}

impl SharedSocket {
    pub(crate) fn new(client: Client, pop: PopInput) -> Self {
        Self {
            client,
            pop,
            opening: Mutex::default(),
        }
    }

    pub(crate) async fn socket(&self) -> Result<Socket, Error> {
        let opening = self.current_opening();
        let opened = opening.get_or_init(|| self.open()).await.clone();
        opened.map_err(|refusal| {
            let remaining = refusal.not_before.saturating_duration_since(Instant::now());
            refusal.failure.asking_to_wait(remaining)
        })
    }

    async fn open(&self) -> Result<Socket, Refusal> {
        let opening = async {
            let try_timeout = self.client.service()?.settings.try_timeout;
            try_once(try_timeout, self.client.open_pipeline(&self.pop)).await
        };
        opening.await.map_err(|failure| {
            let wait = failure.retry_after().max(LEAST_BETWEEN_OPENINGS);
            Refusal {
                not_before: Instant::now() + wait,
                failure,
            }
        })
    }

    fn current_opening(&self) -> Opening {
        let mut opening = self.opening.lock().unwrap_or_else(PoisonError::into_inner);
        let is_over = match opening.get() {
            Some(Ok(socket)) => socket.is_closed(),
            Some(Err(refusal)) => Instant::now() >= refusal.not_before,
            None => false,
        };
        if is_over {
            *opening = Opening::default();
        }
        opening.clone()
    }
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;
    use std::sync::atomic::{AtomicUsize, Ordering};
    use std::time::Duration;

    use tokio::time::sleep;

    use super::SharedSocket;
    use crate::client::{Client, Dependencies};
    use crate::socket_opening::Opened;
    use crate::{Config, PopInput};

    /// A client whose every socket is refused, by a JWT that needs no exchange, and how many were
    /// asked for.
    fn refused_client(retry_after: Option<u32>) -> (Client, Arc<AtomicUsize>) {
        let jwt = "header.eyJodHRwczovL2lkZW50LmV5ZXBvcC5haS9hY2NvdW50LXV1aWQiOiJhIn0.signature";
        let config = Config {
            jwt: Some(jwt.to_owned()),
            ..Config::default()
        };
        let openings = Arc::new(AtomicUsize::new(0));
        let counted = openings.clone();
        let dependencies = Dependencies {
            environment: |_: &str| None,
            execute: Arc::new(|_, _| unreachable!("no request in this test")),
            open_web_socket: Arc::new(move |_, _| {
                counted.fetch_add(1, Ordering::SeqCst);
                let mut response =
                    tokio_tungstenite::tungstenite::http::Response::builder().status(503);
                if let Some(seconds) = retry_after {
                    response = response.header("retry-after", seconds);
                }
                let response = response.body("").unwrap();
                Box::pin(async move { Ok(Opened::Refused(response.into())) })
            }),
            open_file: Arc::new(|_| unreachable!("no file in this test")),
            random: Arc::new(|| 0.5),
        };
        (Client::with_dependencies(config, dependencies), openings)
    }

    async fn asked_to_wait(shared_socket: &SharedSocket) -> Option<Duration> {
        let refusal = shared_socket.socket().await.err();
        refusal.map(|failure| failure.retry_after())
    }

    #[tokio::test(start_paused = true)]
    async fn a_refused_opening_is_not_tried_again_before_eyepop_allows() {
        let (client, openings) = refused_client(Some(5));
        let shared_socket = SharedSocket::new(client, PopInput::from("eyepop.person"));
        asked_to_wait(&shared_socket).await;
        sleep(Duration::from_secs(2)).await;

        let too_soon = asked_to_wait(&shared_socket).await;
        let openings_too_soon = openings.load(Ordering::SeqCst);
        sleep(Duration::from_secs(3)).await;
        asked_to_wait(&shared_socket).await;

        assert_eq!(too_soon, Some(Duration::from_secs(3)));
        assert_eq!((openings_too_soon, openings.load(Ordering::SeqCst)), (1, 2));
    }

    #[tokio::test(start_paused = true)]
    async fn openings_are_apart_even_when_eyepop_names_no_wait() {
        let (client, openings) = refused_client(None);
        let shared_socket = SharedSocket::new(client, PopInput::from("eyepop.person"));

        let waits = [
            asked_to_wait(&shared_socket).await,
            asked_to_wait(&shared_socket).await,
        ];

        assert_eq!(waits, [Some(Duration::from_millis(100)); 2]);
        assert_eq!(openings.load(Ordering::SeqCst), 1);
    }
}
