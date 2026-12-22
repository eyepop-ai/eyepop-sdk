"""Puts a source on the wire."""

from dataclasses import replace
from typing import assert_never

from eyepop._core import frames
from eyepop._core.outputs import Send
from eyepop._core.source import (
    Asset,
    BytesContent,
    Group,
    StreamContent,
    Upload,
    Url,
    set_source_command,
)
from eyepop._core.state import OpenSource, SendState
from eyepop._core.transition import Transition
from eyepop._core.uploads import COMBINED_LIMIT


def send_source(t: Transition, source: OpenSource, send: SendState) -> Transition:
    header = set_source_command(source.id, source.source)
    as_text = Send(frames.encode(header))
    t = t.to(t.state.with_source(replace(source, send=send)))
    uploads = t.state.uploads
    match source.source.media:
        case Url() | Asset():
            return t.emit(as_text)
        case Upload(content=BytesContent(data)) if len(data) <= COMBINED_LIMIT:
            return t.emit(Send(frames.combined(header, data)))
        case Upload(content=StreamContent(length=int(length)) as content) if (
            length <= COMBINED_LIMIT
        ):
            uploads, read = uploads.read_whole(t.state.epoch, header, content, length)
            return t.change(uploads=uploads).emit(read)
        case Upload(content=content):
            return t.change(uploads=uploads.add_chunked(source.id, content)).emit(as_text)
        case Group(members):
            for index, member in enumerate(members):
                if isinstance(member, Upload):
                    uploads = uploads.add_chunked(source.id, member.content, index)
            return t.change(uploads=uploads).emit(as_text)
        case _:
            assert_never(source.source.media)
