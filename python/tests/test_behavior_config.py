from datetime import timedelta
from typing import assert_never

import pytest
from behavior import Case, cases, in_ms, ms, replay

from eyepop._core.config import (
    Anonymous,
    ConfigArgs,
    Exchange,
    ResolvedConfig,
    config_from_environment,
)
from eyepop._core.errors import ErrorKind, EyePopError
from eyepop._core.settings import settings_for


def described(config: ResolvedConfig) -> Case:
    match config.auth:
        case Anonymous():
            auth = {"kind": "anonymous"}
        case Exchange(auth_url, api_key):
            auth = {"kind": "exchange", "authUrl": auth_url.removesuffix("/"), "apiKey": api_key}
        case _:
            assert_never(config.auth)
    shown: Case = {"pipelineUrl": config.pipeline_url.removesuffix("/"), "auth": auth}
    shown["giveUpMs"] = in_ms(config.give_up_after)
    return (
        shown if config.account_uuid is None else shown | {"accountUuid": config.account_uuid.hex}
    )


def problem(case: Case) -> str | None:
    given = case.get("args", {})
    args = ConfigArgs(
        pipeline_url=given.get("pipelineUrl"),
        auth_url=given.get("authUrl"),
        api_key=given.get("apiKey"),
        account_uuid=given.get("accountUuid"),
        give_up_after=ms(given["giveUpMs"]) if "giveUpMs" in given else None,
    )
    try:
        got = described(config_from_environment(case["env"], args))
    except EyePopError as refused:
        if "error" not in case:
            return f"refused with {refused}, want a config"
        if refused.info.kind != case["error"]["kind"]:
            return f"refused with {refused.info.kind}, want {case['error']['kind']}"
        echoed = [text for text in case["error"]["messageLacks"] if text in str(refused)]
        return f"the message echoes {echoed}" if echoed else None
    if "config" not in case:
        return f"built {got}, want an error"
    return None if got == case["config"] else f"built {got}, want {case['config']}"


@cases("config.json")
def test_a_config_case_has_its_stated_outcome(case: Case):
    replay(case, problem)


def pipeline_at(url: str) -> ResolvedConfig:
    return config_from_environment({"EYEPOP_ENV": "local"}, ConfigArgs(pipeline_url=url))


@pytest.mark.parametrize("url", ["http://127.4.5.6", "http://[::1]:9002", "http://LOCALHOST"])
def test_plain_http_to_a_loopback_host_is_accepted(url: str):
    assert pipeline_at(url).pipeline_url == url


@pytest.mark.parametrize(
    "url",
    [
        "ftp://p.example.com",
        "https://",
        "https://:443",
        "https://[::1",
        "https://p.example.com:port",
        "https://p.example.com:99999",
        "https://p.exa\nmple.com",
        "http://localhost.example.com",
        "http://localhost@p.example.com",
    ],
)
def test_a_url_that_is_not_https_with_a_host_is_refused(url: str):
    with pytest.raises(EyePopError) as refused:
        pipeline_at(url)

    assert refused.value.info.kind is ErrorKind.INVALID_CONFIG


def test_an_auth_url_over_plain_http_to_a_remote_host_is_refused():
    args = ConfigArgs(auth_url="http://a.example.com", api_key="fake-key")

    with pytest.raises(EyePopError, match="https"):
        config_from_environment({}, args)


def test_a_refused_url_leaks_through_no_chained_exception():
    with pytest.raises(EyePopError) as refused:
        pipeline_at("https://user:s3cret-pass@[::1")

    assert (refused.value.__cause__, refused.value.__context__) == (None, None)


def test_a_missing_key_says_which_variable_to_set():
    with pytest.raises(EyePopError, match="EYEPOP_API_KEY"):
        config_from_environment({})


def test_the_api_key_is_in_no_repr():
    args = ConfigArgs(api_key="secret-key")

    assert "secret-key" not in repr(args) + repr(config_from_environment({}, args))


def test_the_give_up_limit_of_a_config_is_both_the_give_up_limit_and_the_wait_bound():
    args = ConfigArgs(give_up_after=timedelta(minutes=30))

    settings = settings_for(config_from_environment({"EYEPOP_ENV": "local"}, args))

    assert (settings.give_up_duration, settings.wait_bound) == (timedelta(minutes=30),) * 2
