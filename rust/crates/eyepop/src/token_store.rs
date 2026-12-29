use std::sync::{Arc, Mutex, MutexGuard, PoisonError};

use serde::Deserialize;
use tokio::sync::OnceCell;

use crate::account_jwt::names_an_account;
use crate::http::{Http, Post};
use crate::settings::Settings;
use crate::{Error, ErrorCode};

type Exchange = Arc<OnceCell<Result<String, Error>>>;

#[derive(Default)]
pub(crate) struct TokenStore {
    exchange: Mutex<Exchange>,
}

#[derive(Deserialize)]
struct ExchangeAnswer {
    access_token: String,
}

impl TokenStore {
    pub(crate) async fn token(&self, http: &Http, settings: &Settings) -> Result<String, Error> {
        if names_an_account(&settings.credential) {
            let account_token = settings.credential.clone();
            return Ok(account_token);
        }
        let exchange = self.current_exchange().clone();
        let exchanging = || exchange_credential(http, settings);
        let outcome = exchange.get_or_init(exchanging).await.clone();
        if outcome.is_err() {
            self.forget(&exchange);
        }
        outcome
    }

    fn forget(&self, failed_exchange: &Exchange) {
        let mut current = self.current_exchange();
        if Arc::ptr_eq(&current, failed_exchange) {
            *current = Exchange::default();
        }
    }

    fn current_exchange(&self) -> MutexGuard<'_, Exchange> {
        self.exchange.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

async fn exchange_credential(http: &Http, settings: &Settings) -> Result<String, Error> {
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
    Ok(answer.access_token)
}
