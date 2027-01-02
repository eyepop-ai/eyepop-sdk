use std::collections::HashSet;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::Duration;

use serde::Deserialize;
use tokio::sync::OnceCell;
use tokio::time::Instant;

use crate::account_jwt::names_an_account;
use crate::http::{Http, Post};
use crate::settings::Settings;
use crate::{Error, ErrorCode};

const RENEW_EARLY: Duration = Duration::from_secs(60);

type Exchange = Arc<OnceCell<Result<Token, Error>>>;

#[derive(Clone)]
struct Token {
    value: String,
    renew_at: Instant,
}

#[derive(Default)]
struct State {
    exchange: Exchange,
    refused: HashSet<String>,
}

#[derive(Default)]
pub(crate) struct TokenStore {
    state: Mutex<State>,
}

#[derive(Deserialize)]
struct ExchangeAnswer {
    access_token: String,
    expires_in: u32,
}

impl TokenStore {
    pub(crate) async fn with_token<Answer, Sending>(
        &self,
        http: &Http,
        settings: &Settings,
        send: impl Fn(String) -> Sending,
    ) -> Result<Answer, Error>
    where
        Sending: Future<Output = Result<Answer, Error>>,
    {
        let token = self.token(http, settings).await?;
        let outcome = send(token.clone()).await;
        if !is_token_refused(&outcome) {
            return outcome;
        }
        self.refuse(token);
        let renewed_token = self.token(http, settings).await?;
        let renewed_outcome = send(renewed_token.clone()).await;
        if is_token_refused(&renewed_outcome) {
            self.refuse(renewed_token);
        }
        renewed_outcome
    }

    async fn token(&self, http: &Http, settings: &Settings) -> Result<String, Error> {
        if names_an_account(&settings.credential) {
            let account_token = settings.credential.clone();
            return self.unless_refused(account_token);
        }
        let held_exchange = self.state().exchange.clone();
        let held = self.token_of(&held_exchange, http, settings).await?;
        let is_fresh = Instant::now() < held.renew_at;
        if is_fresh && !self.is_refused(&held.value) {
            return Ok(held.value);
        }
        let next_exchange = self.replace(&held_exchange);
        let renewed = self.token_of(&next_exchange, http, settings).await?;
        self.unless_refused(renewed.value)
    }

    async fn token_of(
        &self,
        exchange: &Exchange,
        http: &Http,
        settings: &Settings,
    ) -> Result<Token, Error> {
        let exchanging = || exchange_credential(http, settings);
        let outcome = exchange.get_or_init(exchanging).await.clone();
        if outcome.is_err() {
            self.replace(exchange);
        }
        outcome
    }

    fn replace(&self, stale_exchange: &Exchange) -> Exchange {
        let mut state = self.state();
        if Arc::ptr_eq(&state.exchange, stale_exchange) {
            state.exchange = Exchange::default();
        }
        state.exchange.clone()
    }

    fn refuse(&self, token: String) {
        self.state().refused.insert(token);
    }

    fn is_refused(&self, token: &str) -> bool {
        self.state().refused.contains(token)
    }

    fn unless_refused(&self, token: String) -> Result<String, Error> {
        if self.is_refused(&token) {
            let refused = Error::own(ErrorCode::Unauthorized);
            return Err(refused);
        }
        Ok(token)
    }

    fn state(&self) -> MutexGuard<'_, State> {
        self.state.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

fn is_token_refused<Answer>(outcome: &Result<Answer, Error>) -> bool {
    outcome.as_ref().is_err_and(Error::refuses_the_token)
}

async fn exchange_credential(http: &Http, settings: &Settings) -> Result<Token, Error> {
    let mut url = settings.auth_url.clone();
    url.set_path("/v1/auth/authenticate");
    url.set_query(None);
    if let Some(account_uuid) = &settings.account_uuid {
        url.query_pairs_mut()
            .append_pair("account_uuid", account_uuid);
    }
    let post = Post {
        url,
        bearer: &settings.credential,
        form: None,
        timeout: settings.request_timeout,
    };
    let answer: ExchangeAnswer = http.post(post).await?;
    if answer.access_token.is_empty() {
        let no_token = Error::own(ErrorCode::UnexpectedAnswer);
        return Err(no_token);
    }
    let lifetime = Duration::from_secs(answer.expires_in.into());
    let renew_at = Instant::now() + lifetime.saturating_sub(RENEW_EARLY);
    Ok(Token {
        value: answer.access_token,
        renew_at,
    })
}
