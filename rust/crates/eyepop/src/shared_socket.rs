use std::sync::{Arc, Mutex, PoisonError};

use tokio::sync::OnceCell;

use crate::socket::Socket;
use crate::{Client, Error, PopInput};

type Opening = Arc<OnceCell<Result<Socket, Error>>>;

/// The one socket the photos of a run share, with its Pop set. One that failed or closed is
/// replaced by the next photo that asks, and all that ask while it opens share how it went.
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
        let opened = opening.get_or_init(|| self.client.open_pipeline(&self.pop));
        opened.await.clone()
    }

    fn current_opening(&self) -> Opening {
        let mut opening = self.opening.lock().unwrap_or_else(PoisonError::into_inner);
        let is_over = match opening.get() {
            Some(Ok(socket)) => socket.is_closed(),
            Some(Err(_)) => true,
            None => false,
        };
        if is_over {
            *opening = Opening::default();
        }
        opening.clone()
    }
}
