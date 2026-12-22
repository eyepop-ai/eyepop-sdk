import re

from eyepop._core.errors import invalid_config

_UUID = re.compile(r"[0-9a-fA-F]{32}|[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}")


def ability_name(name: str) -> tuple[str | None, str | None]:
    """The one name a caller gives an ability, unchanged, as (ability, ability_uuid): the server
    keeps an alias and a UUID apart. Raises EyePopError of kind invalid_config."""
    if ":" in name:
        return name, None
    if _UUID.fullmatch(name):
        return None, name
    raise invalid_config(
        "an ability that is not a UUID needs a tag: add one, such as eyepop.person:latest"
    )
