"""What a Run processes, and the command that asks the server for it."""

from collections.abc import Callable
from dataclasses import dataclass, replace
from enum import Enum, auto
from typing import Any, assert_never

from eyepop._core import wire
from eyepop._core.errors import invalid_config
from eyepop.protocol import Camera, ComponentParams, Roi


@dataclass(frozen=True, slots=True)
class BytesContent:
    data: bytes

    @property
    def length(self) -> int:
        return len(self.data)


@dataclass(frozen=True, slots=True)
class StreamContent:
    """A stream the shell opens each time it sends the upload; the core never calls `open`."""

    open: Callable[[], Any]
    length: int | None = None

    def __post_init__(self) -> None:
        if self.length is not None and self.length < 0:
            raise invalid_config("an upload length cannot be negative")


UploadContent = BytesContent | StreamContent


@dataclass(frozen=True, slots=True)
class Url:
    address: str

    def __post_init__(self) -> None:
        _refuse_blank(self.address, "a URL source needs an address")


@dataclass(frozen=True, slots=True)
class Asset:
    asset_uuid: str

    def __post_init__(self) -> None:
        _refuse_blank(self.asset_uuid, "an asset source needs an asset UUID")


@dataclass(frozen=True, slots=True)
class Upload:
    content_type: str
    content: UploadContent

    def __post_init__(self) -> None:
        _refuse_blank(self.content_type, "an upload needs a content type")


Member = Url | Upload


@dataclass(frozen=True, slots=True)
class Group:
    members: tuple[Member, ...]

    def __post_init__(self) -> None:
        if not self.members:
            raise invalid_config("a group needs members")


Media = Url | Asset | Upload | Group

_STREAM_SCHEMES = ("rtsp://", "rtsps://", "rtmp://", "rtmps://")


class Mode(Enum):
    QUEUE = auto()
    PREEMPT = auto()
    """The server drops the running source and every source it queued."""


@dataclass(frozen=True, slots=True, kw_only=True)
class SourceOptions:
    params: tuple[ComponentParams, ...] | None = None
    roi: Roi | None = None
    camera: Camera | None = None
    fps: str | None = None
    live: bool = False
    mode: Mode = Mode.QUEUE


@dataclass(frozen=True, slots=True)
class Source:
    media: Media
    options: SourceOptions = SourceOptions()

    @property
    def is_live(self) -> bool:
        """A stream url is live by itself, as on the server, and false is never sent.
        A group is never live."""
        match self.media:
            case Group():
                return False
            case Url(address):
                return self.options.live or address.lower().startswith(_STREAM_SCHEMES)
            case _:
                return self.options.live


def set_source_command(source_id: str, source: Source) -> wire.SetSource:
    options = source.options
    command = wire.SetSource(
        source_id,
        params=None if options.params is None else list(options.params),
        fps=options.fps,
        roi=options.roi,
        camera=options.camera,
        live=True if options.live else None,
        mode="preempt" if options.mode is Mode.PREEMPT else None,
    )
    match source.media:
        case Url(address):
            return replace(command, url=address)
        case Asset(asset_uuid):
            return replace(command, asset_uuid=asset_uuid)
        case Upload(content_type):
            return replace(command, upload=wire.SetSourceUpload(content_type))
        case Group(members):
            return replace(command, group=[_group_member(member) for member in members])
        case _:
            assert_never(source.media)


def _group_member(member: Member) -> wire.GroupMember:
    match member:
        case Url(address):
            return wire.GroupMemberUrl(address)
        case Upload(content_type):
            # No length: the server takes one only on a combined group, and a group is chunked.
            return wire.GroupMemberUpload(wire.GroupMemberUploadUpload(content_type))
        case _:
            assert_never(member)


def _refuse_blank(value: str, message: str) -> None:
    if not value.strip():
        raise invalid_config(message)
