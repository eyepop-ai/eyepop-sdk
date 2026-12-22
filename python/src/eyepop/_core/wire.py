"""The generated wire types under plain names. No other module names the internal ones."""

from collections.abc import Mapping
from typing import Any

from eyepop import protocol

Pop = protocol._Pop  # pyright: ignore[reportPrivateUsage]
Command = protocol._Command  # pyright: ignore[reportPrivateUsage]
SetPop = protocol._SetPop  # pyright: ignore[reportPrivateUsage]
SetSource = protocol._SetSource  # pyright: ignore[reportPrivateUsage]
SetSourceUpload = protocol._SetSourceUpload  # pyright: ignore[reportPrivateUsage]
GroupMember = protocol._GroupMember  # pyright: ignore[reportPrivateUsage]
GroupMemberUrl = protocol._GroupMemberUrl  # pyright: ignore[reportPrivateUsage]
GroupMemberUpload = protocol._GroupMemberUpload  # pyright: ignore[reportPrivateUsage]
GroupMemberUploadUpload = protocol._GroupMemberUploadUpload  # pyright: ignore[reportPrivateUsage]
StopSource = protocol._StopSource  # pyright: ignore[reportPrivateUsage]
Uploaded = protocol._Uploaded  # pyright: ignore[reportPrivateUsage]
GetGraph = protocol._GetGraph  # pyright: ignore[reportPrivateUsage]
Ping = protocol._Ping  # pyright: ignore[reportPrivateUsage]
Quit = protocol._Quit  # pyright: ignore[reportPrivateUsage]
Message = protocol._Message  # pyright: ignore[reportPrivateUsage]
Result = protocol._Result  # pyright: ignore[reportPrivateUsage]
Pong = protocol._Pong  # pyright: ignore[reportPrivateUsage]
Send = protocol._Send  # pyright: ignore[reportPrivateUsage]
Credit = protocol._Credit  # pyright: ignore[reportPrivateUsage]
Done = protocol._Done  # pyright: ignore[reportPrivateUsage]
ErrorMessage = protocol._ErrorMessage  # pyright: ignore[reportPrivateUsage]
UnknownMessage = protocol._UnknownMessage  # pyright: ignore[reportPrivateUsage]
decode_message = protocol._decode_message  # pyright: ignore[reportPrivateUsage]
MAX_LEVELS = protocol._MAX_DEPTH  # pyright: ignore[reportPrivateUsage]
_VARIANTS = protocol._MESSAGE_VARIANTS  # pyright: ignore[reportPrivateUsage]


def is_known_message(value: Mapping[str, Any]) -> bool:
    """Whether the schema has its type. The generated variants say so: no second list to keep."""
    return any(matches(dict(value)) for matches, _ in _VARIANTS)
