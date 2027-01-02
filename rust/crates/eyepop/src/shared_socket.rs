use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::Duration;

use tokio::sync::OnceCell;
use tokio::time::Instant;

use crate::retry::{try_once, wait_before_next_try};
use crate::socket::Socket;
use crate::{Client, Error, ErrorCode, PopInput};

/// Keeps openings to ten a second, however short the random wait comes out.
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
/// as its own limit ran out.
///
/// A failed opening is one that was refused, or whose socket closed before any photo was sent on
/// it. The next waits as long as EyePop asked, and longer with each failure in a row. Whoever asks
/// sooner gets the same failure at once, with the wait that remains, so that no photo counts one
/// opening twice.
pub(crate) struct SharedSocket {
    client: Client,
    pop: PopInput,
    openings: Mutex<Openings>,
}

#[derive(Default)]
struct Openings {
    latest: Opening,
    failed_in_a_row: u32,
}

impl Openings {
    /// Counts one more failed opening, which sets when the next may follow.
    fn refusal(&mut self, failure: Error, share: f64) -> Refusal {
        let wait = wait_before_next_try(self.failed_in_a_row, share, failure.retry_after());
        self.failed_in_a_row = self.failed_in_a_row.saturating_add(1);
        Refusal {
            not_before: Instant::now() + wait.max(LEAST_BETWEEN_OPENINGS),
            failure,
        }
    }
}

impl SharedSocket {
    pub(crate) fn new(client: Client, pop: PopInput) -> Self {
        Self {
            client,
            pop,
            openings: Mutex::default(),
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
        let opened = opening.await;
        opened.map_err(|failure| {
            let share = self.share();
            self.openings().refusal(failure, share)
        })
    }

    /// A random share of the longest wait.
    fn share(&self) -> f64 {
        let service = self.client.service();
        service.map_or(1.0, |service| (service.random)())
    }

    fn current_opening(&self) -> Opening {
        let mut openings = self.openings();
        match openings.latest.get() {
            Some(Ok(socket)) if socket.is_closed() => {
                if socket.has_carried_a_source() {
                    *openings = Openings::default();
                } else {
                    let lost = Error::own(ErrorCode::ConnectionFailed);
                    let refusal = openings.refusal(lost, self.share());
                    openings.latest = Arc::new(OnceCell::new_with(Some(Err(refusal))));
                }
            }
            Some(Err(refusal)) if Instant::now() >= refusal.not_before => {
                openings.latest = Opening::default();
            }
            _ => {}
        }
        openings.latest.clone()
    }

    fn openings(&self) -> MutexGuard<'_, Openings> {
        self.openings.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;
    use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
    use std::time::Duration;

    use futures_util::{SinkExt, StreamExt};
    use tokio::sync::Notify;
    use tokio::time::sleep;
    use tokio_tungstenite::WebSocketStream;
    use tokio_tungstenite::tungstenite::Message;
    use tokio_tungstenite::tungstenite::protocol::Role;

    use super::SharedSocket;
    use crate::client::{Client, Dependencies};
    use crate::socket::WebSocket;
    use crate::socket_opening::{OpenWebSocket, Opened};
    use crate::{Config, PopInput};

    /// A client that signs in by a JWT that needs no exchange.
    fn client_opening(open_web_socket: OpenWebSocket) -> Client {
        let jwt = "header.eyJodHRwczovL2lkZW50LmV5ZXBvcC5haS9hY2NvdW50LXV1aWQiOiJhIn0.signature";
        let config = Config {
            jwt: Some(jwt.to_owned()),
            ..Config::default()
        };
        let dependencies = Dependencies {
            environment: |_: &str| None,
            execute: Arc::new(|_, _| unreachable!("no request in this test")),
            open_web_socket,
            open_file: Arc::new(|_| unreachable!("no file in this test")),
            random: Arc::new(|| 0.5),
        };
        Client::with_dependencies(config, dependencies)
    }

    fn refusal(retry_after: Option<u32>) -> Opened {
        let mut response = tokio_tungstenite::tungstenite::http::Response::builder().status(503);
        if let Some(seconds) = retry_after {
            response = response.header("retry-after", seconds);
        }
        Opened::Refused(response.body("").unwrap().into())
    }

    /// A client whose every socket is refused, and how many were asked for.
    fn refused_client(retry_after: Option<u32>) -> (Client, Arc<AtomicUsize>) {
        let openings = Arc::new(AtomicUsize::new(0));
        let counted = openings.clone();
        let client = client_opening(Arc::new(move |_, _| {
            counted.fetch_add(1, Ordering::SeqCst);
            let refused = refusal(retry_after);
            Box::pin(async move { Ok(refused) })
        }));
        (client, openings)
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
    async fn openings_without_a_named_wait_are_tried_ever_further_apart() {
        let (client, openings) = refused_client(None);
        let shared_socket = SharedSocket::new(client, PopInput::from("eyepop.person"));

        let first = asked_to_wait(&shared_socket).await;
        let asked_at_once = asked_to_wait(&shared_socket).await;
        sleep(Duration::from_millis(500)).await;
        let second = asked_to_wait(&shared_socket).await;

        let half_second = Some(Duration::from_millis(500));
        assert_eq!((first, asked_at_once), (half_second, half_second));
        assert_eq!(second, Some(Duration::from_secs(1)));
        assert_eq!(openings.load(Ordering::SeqCst), 2);
    }

    /// A client whose openings are refused until `accepting` is set. An accepted socket takes the
    /// Pop and stays open until `hang_up` is notified.
    fn client_refusing_until(accepting: Arc<AtomicBool>, hang_up: Arc<Notify>) -> Client {
        client_opening(Arc::new(move |_, _| {
            let is_accepting = accepting.load(Ordering::SeqCst);
            let hang_up = hang_up.clone();
            Box::pin(async move {
                if !is_accepting {
                    return Ok(refusal(None));
                }
                let (client_end, server_end) = tokio::io::duplex(1024);
                let client = WebSocketStream::from_raw_socket(client_end, Role::Client, None).await;
                let mut server =
                    WebSocketStream::from_raw_socket(server_end, Role::Server, None).await;
                tokio::spawn(async move {
                    server.next().await;
                    let pop_answer = r#"{"type":"result","id":"pop"}"#;
                    server.send(Message::text(pop_answer)).await.unwrap();
                    hang_up.notified().await;
                });
                let client: Box<dyn WebSocket> = Box::new(client);
                Ok(Opened::Socket(client))
            })
        }))
    }

    #[tokio::test(start_paused = true)]
    async fn the_wait_starts_again_after_a_socket_that_carried_a_photo() {
        let accepting = Arc::new(AtomicBool::new(false));
        let hang_up = Arc::new(Notify::new());
        let client = client_refusing_until(accepting.clone(), hang_up.clone());
        let shared_socket = SharedSocket::new(client, PopInput::from("eyepop.person"));
        asked_to_wait(&shared_socket).await;
        sleep(Duration::from_millis(500)).await;
        asked_to_wait(&shared_socket).await;
        sleep(Duration::from_secs(1)).await;

        accepting.store(true, Ordering::SeqCst);
        let socket = shared_socket.socket().await.unwrap();
        socket.carries_a_source();
        hang_up.notify_one();
        while !socket.is_closed() {
            sleep(Duration::from_millis(1)).await;
        }
        accepting.store(false, Ordering::SeqCst);

        let wait = asked_to_wait(&shared_socket).await;
        assert_eq!(wait, Some(Duration::from_millis(500)));
    }
}
