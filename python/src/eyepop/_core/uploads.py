from dataclasses import dataclass, replace

from eyepop._core import frames, wire
from eyepop._core.outputs import Output, ReadExtent, ReadUpload, Send
from eyepop._core.source import UploadContent

COMBINED_LIMIT = 8 * 1024 * 1024
_CHUNK_SIZE = 64 * 1024


@dataclass(frozen=True, slots=True)
class WholeUpload:
    """Waits for all its bytes, to go in one frame with its header."""

    source_id: str
    token: int
    header: wire.SetSource


@dataclass(frozen=True, slots=True)
class ChunkedUpload:
    """Its header is sent; its bytes follow as the server grants credit."""

    source_id: str
    token: int
    member: int | None
    content: UploadContent
    credit: int = 0
    sent: int = 0
    reading: bool = False

    @property
    def left(self) -> int | None:
        return None if self.content.length is None else self.content.length - self.sent


UploadTask = WholeUpload | ChunkedUpload


@dataclass(frozen=True, slots=True)
class Uploads:
    """The uploads whose bytes are not all sent. Each send of a source gets a token of its own, so
    the answer to a read of an earlier send finds no task."""

    tasks: tuple[UploadTask, ...] = ()
    next_token: int = 1

    def read_whole(
        self, epoch: int, header: wire.SetSource, content: UploadContent, length: int
    ) -> tuple["Uploads", ReadUpload]:
        task = WholeUpload(header.id, self.next_token, header)
        read = ReadUpload(epoch, header.id, task.token, None, content, length, ReadExtent.WHOLE)
        return self._adding(task), read

    def add_chunked(
        self, source_id: str, content: UploadContent, member: int | None = None
    ) -> "Uploads":
        return self._adding(ChunkedUpload(source_id, self.next_token, member, content))

    def is_unsent(self, source_id: str) -> bool:
        """Whether the server has yet to hear of the source: its header waits for its bytes."""
        return any(isinstance(t, WholeUpload) and t.source_id == source_id for t in self.tasks)

    def awaits(self, source_id: str, token: int) -> bool:
        return self._task(source_id, token) is not None

    def grant(
        self, epoch: int, source_id: str, member: int | None, credit: int
    ) -> tuple["Uploads", tuple[Output, ...]]:
        for task in self.tasks:
            if (
                isinstance(task, ChunkedUpload)
                and task.source_id == source_id
                and task.member == member
            ):
                granted = replace(task, credit=task.credit + credit)
                return self._replacing(task, granted)._read_next(epoch)
        return self, ()

    def answer(
        self, epoch: int, source_id: str, token: int, data: bytes, last: bool
    ) -> tuple["Uploads", tuple[Output, ...]]:
        task = self._task(source_id, token)
        if task is None:
            return self, ()
        if isinstance(task, WholeUpload):
            return self._replacing(task), (Send(frames.combined(task.header, data)),)
        sent = (Send(frames.chunk(data)),) if data else ()
        spent = replace(
            task, credit=task.credit - len(data), sent=task.sent + len(data), reading=False
        )
        # With a known length the last byte ends it: an empty read might wait for credit for ever.
        if last or (spent.left is not None and spent.left <= 0):
            uploaded = Send(frames.encode(wire.Uploaded(source_id, task.member)))
            uploads, reads = self._replacing(task)._read_next(epoch)
            return uploads, (*sent, uploaded, *reads)
        uploads, reads = self._replacing(task, spent)._read_next(epoch)
        return uploads, (*sent, *reads)

    def remove(self, epoch: int, source_id: str) -> tuple["Uploads", tuple[Output, ...]]:
        """The next upload may be waiting on this one, so it looks again."""
        kept = tuple(task for task in self.tasks if task.source_id != source_id)
        return replace(self, tasks=kept)._read_next(epoch)

    def cleared(self) -> "Uploads":
        return replace(self, tasks=())

    def _read_next(self, epoch: int) -> tuple["Uploads", tuple[Output, ...]]:
        # Only the first may read, because a chunk frame names no upload.
        first = next((task for task in self.tasks if isinstance(task, ChunkedUpload)), None)
        if first is None or first.reading or first.credit <= 0:
            return self, ()
        count = min(first.credit, _CHUNK_SIZE)
        read = ReadUpload(
            epoch,
            first.source_id,
            first.token,
            first.member,
            first.content,
            count if first.left is None else min(count, first.left),
            ReadExtent.CHUNK,
        )
        return self._replacing(first, replace(first, reading=True)), (read,)

    def _task(self, source_id: str, token: int) -> UploadTask | None:
        return next((t for t in self.tasks if t.source_id == source_id and t.token == token), None)

    def _adding(self, task: UploadTask) -> "Uploads":
        return Uploads((*self.tasks, task), self.next_token + 1)

    def _replacing(self, old: UploadTask, *new: UploadTask) -> "Uploads":
        place = self.tasks.index(old)
        return replace(self, tasks=(*self.tasks[:place], *new, *self.tasks[place + 1 :]))
