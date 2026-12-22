import re
from collections.abc import Mapping
from dataclasses import dataclass, field
from datetime import timedelta
from ipaddress import ip_address
from urllib.parse import urlsplit
from uuid import UUID

from eyepop._core.errors import invalid_config
from eyepop._core.settings import Settings

_UUID = re.compile(r"[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}|[0-9a-fA-F]{32}")
_BLANK_OR_CONTROL = re.compile(r"[\s\x00-\x1f\x7f]")


@dataclass(frozen=True, slots=True)
class Anonymous:
    """No exchange: the pipeline takes anonymous sockets."""


@dataclass(frozen=True, slots=True)
class Exchange:
    auth_url: str
    # Out of the repr, which ends up in logs.
    api_key: str = field(repr=False)


Auth = Anonymous | Exchange


@dataclass(frozen=True, slots=True)
class ResolvedConfig:
    """What a Pipeline connects with. One that exists is valid: nothing checks it again."""

    pipeline_url: str
    auth: Auth
    account_uuid: UUID | None
    give_up_after: timedelta


@dataclass(frozen=True, slots=True, kw_only=True)
class ConfigArgs:
    """Explicit values, which win over the environment. A blank one counts as unset."""

    pipeline_url: str | None = None
    auth_url: str | None = None
    api_key: str | None = field(default=None, repr=False)
    account_uuid: str | None = None
    give_up_after: timedelta | None = None
    """Not read from the environment."""


@dataclass(frozen=True, slots=True)
class _Deployment:
    pipeline_url: str
    auth_url: str | None


_DEPLOYMENTS = {
    "production": _Deployment("https://pipeline.eyepop.ai", "https://compute.eyepop.ai"),
    "local": _Deployment("http://127.0.0.1:9002", None),
}


def config_from_environment(
    environment: Mapping[str, str], args: ConfigArgs | None = None
) -> ResolvedConfig:
    """Raises EyePopError of kind invalid_config. No message echoes a value: it may be a secret."""
    args = args or ConfigArgs()

    def setting(explicit: str | None, variable: str) -> str | None:
        return _non_blank(explicit) or _non_blank(environment.get(variable))

    deployment = _DEPLOYMENTS.get(setting(None, "EYEPOP_ENV") or "production")
    if deployment is None:
        raise invalid_config("unknown environment")
    account_uuid = setting(args.account_uuid, "EYEPOP_ACCOUNT_UUID")
    return ResolvedConfig(
        _checked_url(setting(args.pipeline_url, "EYEPOP_URL") or deployment.pipeline_url),
        _auth(
            setting(args.auth_url, "EYEPOP_AUTH_URL") or deployment.auth_url,
            setting(args.api_key, "EYEPOP_API_KEY"),
        ),
        None if account_uuid is None else _checked_uuid(account_uuid),
        _checked_limit(args.give_up_after),
    )


def _checked_limit(given: timedelta | None) -> timedelta:
    # A zero timedelta is falsy, and it is refused, not replaced by the default.
    limit = Settings().give_up_duration if given is None else given
    if limit <= timedelta(0):
        raise invalid_config("the give-up limit must be more than zero")
    return limit


def _non_blank(value: str | None) -> str | None:
    return value if value and value.strip() else None


def _auth(auth_url: str | None, api_key: str | None) -> Auth:
    match auth_url, api_key:
        case None, None:
            return Anonymous()
        case None, _:
            raise invalid_config("an API key needs an auth URL")
        case _, None:
            raise invalid_config("an auth URL needs an API key: set EYEPOP_API_KEY")
        case url, key:
            return Exchange(_checked_url(url), key)


def _checked_url(url: str) -> str:
    if not _is_allowed(url):
        raise invalid_config(
            "a URL must be https, or http to a loopback host, and hold no user info"
        )
    return url


def _is_allowed(url: str) -> bool:
    # urlsplit drops some of these characters instead of refusing them.
    if _BLANK_OR_CONTROL.search(url):
        return False
    try:
        parts = urlsplit(url)
        host, _ = parts.hostname, parts.port  # reading the port checks it
    except ValueError:
        return False
    # A password in a URL would be printed wherever the URL is.
    if not host or "@" in parts.netloc:
        return False
    # Plain http would send the API key or the token in the clear.
    return parts.scheme == "https" or (parts.scheme == "http" and _is_loopback(host))


def _is_loopback(host: str) -> bool:
    if host == "localhost":
        return True
    try:
        return ip_address(host).is_loopback
    except ValueError:
        return False


def _checked_uuid(text: str) -> UUID:
    # UUID() also takes braces, a urn: prefix and misplaced hyphens.
    if not _UUID.fullmatch(text):
        raise invalid_config("the account UUID is not a UUID")
    return UUID(text)
