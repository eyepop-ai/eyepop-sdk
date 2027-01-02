//! The real opener against a server on this machine, as no server in memory has TLS or a handshake.

use base64::Engine;
use base64::engine::general_purpose::URL_SAFE_NO_PAD;
use futures_util::StreamExt;
use serde_json::json;
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::TcpListener;
use tokio_tungstenite::accept_hdr_async;
use tokio_tungstenite::tungstenite::handshake::server::{Request, Response};
use tokio_tungstenite::tungstenite::http::HeaderValue;

use crate::{Client, Config, ErrorCode};

/// A client of a server on this machine, with a JWT that needs no exchange.
fn client_of(scheme: &str, listener: &TcpListener) -> Client {
    let claims = json!({ "https://ident.eyepop.ai/account-uuid": "account" });
    let payload = URL_SAFE_NO_PAD.encode(claims.to_string());
    let address = listener.local_addr().unwrap();
    let config = Config {
        jwt: Some(format!("header.{payload}.signature")),
        pipeline_url: Some(format!("{scheme}://{address}")),
        user_agent: Some("my-app/1.0".to_owned()),
        ..Config::default()
    };
    Client::with_config(config)
}

#[tokio::test]
async fn a_socket_opens_over_the_network_with_its_token_and_user_agent() {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let client = client_of("http", &listener);
    let serving = tokio::spawn(async move {
        let (connection, _) = listener.accept().await.unwrap();
        let mut offered = None;
        let answer = |request: &Request, mut response: Response| {
            offered = Some(request.headers().clone());
            let protocol = HeaderValue::from_static("eyepop.v1");
            response
                .headers_mut()
                .insert("sec-websocket-protocol", protocol);
            Ok(response)
        };
        let mut server = accept_hdr_async(connection, answer).await.unwrap();
        let received = server.next().await.unwrap().unwrap();
        (offered.unwrap(), received)
    });

    let socket = client.open_socket().await.unwrap();
    socket.send(&json!({ "type": "ping" })).await.unwrap();

    let (offered, received) = serving.await.unwrap();
    let subprotocols = offered["sec-websocket-protocol"].to_str().unwrap();
    assert!(subprotocols.starts_with("eyepop.v1, eyepop.bearer.header."));
    assert_eq!(offered["user-agent"], "my-app/1.0");
    assert_eq!(received.to_text().unwrap(), r#"{"type":"ping"}"#);
}

// An app may compile in both of rustls's crypto providers, as the dev-dependencies do here.
#[tokio::test]
async fn a_tls_socket_with_two_crypto_providers_compiled_in_fails_without_a_panic() {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let client = client_of("https", &listener);
    tokio::spawn(async move { drop(listener.accept().await) });

    let failure = client.open_socket().await.err();

    let code = failure.map(|failure| failure.code);
    assert_eq!(code, Some(ErrorCode::ConnectionFailed));
}

// The subprotocols of the opening hold the token, and reqwest only strips `Authorization` from a
// request it sends on to another host.
#[tokio::test]
async fn a_redirected_socket_is_not_followed() {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let other_host = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let client = client_of("http", &listener);
    let location = other_host.local_addr().unwrap();
    tokio::spawn(async move {
        let (mut connection, _) = listener.accept().await.unwrap();
        let mut request = [0; 4096];
        let received = connection.read(&mut request).await.unwrap();
        assert!(received > 0);
        let redirect = format!(
            "HTTP/1.1 302 Found\r\nlocation: http://{location}/\r\ncontent-length: 0\r\n\r\n"
        );
        connection.write_all(redirect.as_bytes()).await.unwrap();
    });
    let followed = tokio::spawn(async move { drop(other_host.accept().await) });

    let failure = client.open_socket().await.err();

    let code = failure.map(|failure| failure.code);
    assert_eq!(code, Some(ErrorCode::UnexpectedAnswer));
    assert!(!followed.is_finished());
}
