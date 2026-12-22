import type { Integer, SetSource } from '../protocol'
import { chunkFrame, combinedFrame } from './frames'
import type { UploadRead } from './input'
import { emit, send, update, type Progress } from './progress'
import { contentLength, type UploadContent } from './source'

const COMBINED_LIMIT = 8 * 1024 * 1024
const CHUNK_SIZE = 64 * 1024

/** Read whole and sent with its header in one frame, so the server does not know the source yet. */
interface WholeUpload {
  readonly kind: 'whole'
  readonly id: string
  readonly token: number
  readonly header: SetSource
}

/** Sent in chunks, as the server grants credit. */
interface ChunkedUpload {
  readonly kind: 'chunked'
  readonly id: string
  readonly token: number
  readonly member?: number
  readonly content: UploadContent
  readonly credit: number
  readonly sent: number
  readonly read: 'none' | 'inFlight'
}

export type UploadTask = WholeUpload | ChunkedUpload

export function startUpload(progress: Progress, header: SetSource, content: UploadContent): Progress {
  const length = contentLength(content)
  if (length === undefined || length > COMBINED_LIMIT) {
    return addChunkedUpload(send(progress, header), header.id, content)
  }
  if (content.kind === 'bytes') {
    return emit(progress, { kind: 'send', frame: combinedFrame(header, content.bytes) })
  }
  const { epoch, nextId: token, uploads } = progress.state
  const { id } = header
  return update(emit(progress, { kind: 'readUpload', epoch, id, token, content, count: length, extent: 'whole' }), {
    nextId: token + 1,
    uploads: [...uploads, { kind: 'whole', id, token, header }],
  })
}

export function addChunkedUpload(progress: Progress, id: string, content: UploadContent, member?: number): Progress {
  const { nextId: token, uploads } = progress.state
  return update(progress, {
    nextId: token + 1,
    uploads: [...uploads, { kind: 'chunked', id, token, member, content, credit: 0, sent: 0, read: 'none' }],
  })
}

export function addCredit(progress: Progress, id: string, member: Integer | undefined, bytes: Integer): Progress {
  const index = member === undefined ? undefined : Number(member)
  const task = progress.state.uploads.filter(isChunked).find((upload) => upload.id === id && upload.member === index)
  return task === undefined ? progress : pump(replace(progress, { ...task, credit: task.credit + Number(bytes) }))
}

/** An answer to a read of an earlier send of the source finds no task, because each send has a token of its own. */
export function findUpload(progress: Progress, id: string, token: number): UploadTask | undefined {
  return progress.state.uploads.find((upload) => upload.id === id && upload.token === token)
}

export function uploadRead(progress: Progress, { id, token, data, last }: UploadRead): Progress {
  const task = findUpload(progress, id, token)
  if (task === undefined) return progress
  if (task.kind === 'whole') {
    return remove(emit(progress, { kind: 'send', frame: combinedFrame(task.header, data) }), task)
  }
  const written = data.length > 0 ? emit(progress, { kind: 'send', frame: chunkFrame(data) }) : progress
  const sent = task.sent + data.length
  // With a known length the upload is over when its bytes are sent: waiting for an empty read would stall on spent credit.
  if (last || sent >= (contentLength(task.content) ?? Infinity)) {
    return pump(remove(send(written, { type: 'uploaded', id, member: task.member, raw: {} }), task))
  }
  return pump(replace(written, { ...task, credit: task.credit - data.length, sent, read: 'none' }))
}

/** The next upload may be waiting for this one, so every removal looks again. */
export function removeUploads(progress: Progress, id: string): Progress {
  return pump(update(progress, { uploads: progress.state.uploads.filter((upload) => upload.id !== id) }))
}

// Only the first chunked upload may send, because a chunk frame names no upload.
function pump(progress: Progress): Progress {
  const { epoch, uploads } = progress.state
  const current = uploads.find(isChunked)
  if (current === undefined || current.read === 'inFlight' || current.credit <= 0) return progress
  const { id, token, member, content, credit, sent } = current
  const count = Math.min(credit, CHUNK_SIZE, (contentLength(content) ?? Infinity) - sent)
  const asked = emit(progress, { kind: 'readUpload', epoch, id, token, member, content, count, extent: 'chunk' })
  return replace(asked, { ...current, read: 'inFlight' })
}

function isChunked(task: UploadTask): task is ChunkedUpload {
  return task.kind === 'chunked'
}

function replace(progress: Progress, task: UploadTask): Progress {
  return update(progress, {
    uploads: progress.state.uploads.map((upload) => (upload.token === task.token ? task : upload)),
  })
}

function remove(progress: Progress, task: UploadTask): Progress {
  return update(progress, { uploads: progress.state.uploads.filter((upload) => upload.token !== task.token) })
}
