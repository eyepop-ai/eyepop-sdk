use std::sync::Arc;

use reqwest::header::{
    CONNECTION, HeaderMap, HeaderValue, SEC_WEBSOCKET_ACCEPT, SEC_WEBSOCKET_KEY,
    SEC_WEBSOCKET_PROTOCOL, SEC_WEBSOCKET_VERSION, UPGRADE, USER_AGENT,
};
use reqwest::{Client, Request, Response, StatusCode};
use tokio_tungstenite::WebSocketStream;
use tokio_tungstenite::tungstenite::handshake::client::generate_key;
use tokio_tungstenite::tungstenite::handshake::derive_accept_key;
use tokio_tungstenite::tungstenite::protocol::Role;

use crate::http::{BoxFuture, Http, lost, unsendable};
use crate::settings::Settings;
use crate::socket::WebSocket;
use crate::{Error, ErrorCode};

const SUBPROTOCOL: &str = "eyepop.v1";

pub(crate) enum Opened {
    Socket(Box<dyn WebSocket>),
    /// EyePop answered the opening with a refusal, as it answers any request.
    Refused(Response),
}

pub(crate) type OpenWebSocket =
    Arc<dyn Fn(Client, Request) -> BoxFuture<Result<Opened, Error>> + Send + Sync>;

pub(crate) fn socket_request(
    http: &Http,
    settings: &Settings,
    token: &str,
) -> Result<Request, Error> {
    let mut url = settings.pipeline_url.clone();
    url.set_path("/api/v1/pipeline");
    url.set_query(None);
    let subprotocols = format!("{SUBPROTOCOL}, eyepop.bearer.{token}");
    // A token that cannot go in a header is not one EyePop made. It stays out of the error.
    let mut subprotocols =
        HeaderValue::from_str(&subprotocols).map_err(|_| Error::own(ErrorCode::Unauthorized))?;
    subprotocols.set_sensitive(true);
    let upgrade = http
        .socket_client
        .get(url)
        .header(CONNECTION, "Upgrade")
        .header(UPGRADE, "websocket")
        .header(SEC_WEBSOCKET_VERSION, "13")
        .header(SEC_WEBSOCKET_KEY, generate_key())
        .header(SEC_WEBSOCKET_PROTOCOL, subprotocols);
    let named = match &http.user_agent {
        Some(user_agent) => upgrade.header(USER_AGENT, user_agent),
        None => upgrade,
    };
    named.build().map_err(unsendable)
}

/// Opens the socket through reqwest, so that it has the TLS and the proxy of every other request.
pub(crate) fn open_over_network(
    client: Client,
    request: Request,
) -> BoxFuture<Result<Opened, Error>> {
    let opening = async move {
        let key = request.headers().get(SEC_WEBSOCKET_KEY).cloned();
        let response = client.execute(request).await.map_err(lost)?;
        let status = response.status();
        if status.is_client_error() || status.is_server_error() {
            return Ok(Opened::Refused(response));
        }
        let accepted = status == StatusCode::SWITCHING_PROTOCOLS
            && key.is_some_and(|key| accepts(response.headers(), &key));
        if !accepted {
            return Err(Error::own(ErrorCode::UnexpectedAnswer));
        }
        let connection = response.upgrade().await.map_err(lost)?;
        let web_socket = WebSocketStream::from_raw_socket(connection, Role::Client, None).await;
        let web_socket: Box<dyn WebSocket> = Box::new(web_socket);
        Ok(Opened::Socket(web_socket))
    };
    Box::pin(opening)
}

/// Whether the answer is to this key and speaks the subprotocol that was asked for.
fn accepts(answer: &HeaderMap, key: &HeaderValue) -> bool {
    let header = |name| answer.get(name).map(HeaderValue::as_bytes);
    let accept_key = derive_accept_key(key.as_bytes());
    header(SEC_WEBSOCKET_ACCEPT) == Some(accept_key.as_bytes())
        && header(SEC_WEBSOCKET_PROTOCOL) == Some(SUBPROTOCOL.as_bytes())
}

#[cfg(test)]
mod tests {
    use reqwest::header::{HeaderMap, HeaderValue, SEC_WEBSOCKET_ACCEPT, SEC_WEBSOCKET_PROTOCOL};

    use super::accepts;

    #[test]
    fn only_an_answer_to_this_key_that_speaks_eyepop_is_accepted() {
        // The key and its answer are the example of RFC 6455.
        let key = HeaderValue::from_static("dGhlIHNhbXBsZSBub25jZQ==");
        let right_accept = "s3pPLMBiTxaQ9kYGzzhZRbK+xOo=";
        let answers = [
            (right_accept, "eyepop.v1"),
            ("another", "eyepop.v1"),
            (right_accept, "chat"),
        ];
        let is_accepted = |(accept, protocol): (&'static str, &'static str)| {
            let mut answer = HeaderMap::new();
            answer.insert(SEC_WEBSOCKET_ACCEPT, HeaderValue::from_static(accept));
            answer.insert(SEC_WEBSOCKET_PROTOCOL, HeaderValue::from_static(protocol));
            accepts(&answer, &key)
        };

        let accepted = answers.map(is_accepted);

        assert_eq!(accepted, [true, false, false]);
    }
}
