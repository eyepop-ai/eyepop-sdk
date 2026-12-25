import { aborted } from './abort.ts'
import type { Context } from './context.ts'
import { fileAt, pathOf } from './local-file.ts'
import type { Playable } from './playable.ts'
import { endOf, newPlayback, onDrop, onMessage, onStop } from './playback.ts'
import type { Message } from './protocol.generated.ts'
import type { Tries } from './retry.ts'
import { withEvents } from './run-events.ts'
import type { Connection, Socket } from './socket.ts'
import type { Run } from './types.ts'
import { newUpload, onUpload, type UploadEvent } from './upload.ts'

const sourceId = 'source-1'
const untypedVideo = 'video/*'

type PlayableMedia = Extract<Playable, { kind: 'video' | 'livestream' }>

export interface Player {
  connect(): Connection
  whenFinished(): void
}

export type Retries = (start: () => Promise<{ ended: Promise<void> }>, context: Context, tries: Tries) => Promise<void>

function uploader(socket: Socket, file: Blob): (event: UploadEvent) => void {
  let upload = newUpload(file.size)

  function advance(event: UploadEvent) {
    const step = onUpload(upload, event)
    upload = step.upload
    if (step.action?.type === 'uploaded') socket.send({ type: 'uploaded', id: sourceId })
    if (step.action?.type === 'chunk') {
      socket.sendChunk(file.slice(step.action.from, step.action.to))
      advance({ type: 'chunkSent' })
    }
  }

  return advance
}

function originOf(media: string | Blob) {
  return typeof media === 'string' ? { url: media } : { upload: { contentType: media.type || untypedVideo } }
}

export function runMedia(
  { source, media, options }: PlayableMedia,
  retries: Retries,
  { connect, whenFinished }: Player,
): Run {
  const stopping = new AbortController()
  let playback = newPlayback

  function receive(message: Message): boolean {
    const step = onMessage(playback, message, source)
    playback = step.playback
    if (step.status) emit('status', step.status)
    if (step.result) emit('result', step.result)
    return message.type === 'end'
  }

  async function start(connection: Connection, origin: string | Blob): Promise<{ ended: Promise<void> }> {
    const socket = await connection.socket()
    if (stopping.signal.aborted) throw stopping.signal.reason
    const over = new AbortController()
    const advanceUpload = typeof origin === 'string' ? () => {} : uploader(socket, origin)
    stopping.signal.addEventListener(
      'abort',
      () => {
        advanceUpload({ type: 'stopped' })
        socket.send({ type: 'stopSource', id: sourceId })
      },
      { signal: over.signal },
    )
    const started = Promise.withResolvers<void>()
    const ended = socket
      .ask({ ...options, type: 'setSource', id: sourceId, ...originOf(origin) }, (message) => {
        if (message.type === 'start') started.resolve()
        if (message.type === 'send' || message.type === 'credit' || message.type === 'end') advanceUpload(message)
        return receive(message)
      })
      .finally(() => over.abort())
    await Promise.race([started.promise, ended])
    return {
      ended: ended.catch((error) => {
        playback = onDrop(playback)
        throw error
      }),
    }
  }

  async function play(): Promise<void> {
    const connection = connect()
    stopping.signal.addEventListener('abort', connection.close, { once: true })
    const tries: Tries = {
      stop: stopping.signal,
      onRetry: (error, retryInMs) => emit('status', { state: 'retrying', error, retryInMs }),
      onStatus: (status) => emit('status', status),
    }
    const path = typeof media === 'string' ? pathOf(media) : undefined
    const origin = path === undefined ? media : await fileAt(path, connection.context.readFile)
    stopping.signal.throwIfAborted()
    return retries(() => start(connection, origin), connection.context, tries)
  }

  const { on, emit } = withEvents(async (): Promise<void> => {
    try {
      await Promise.race([play(), aborted(stopping.signal)])
    } finally {
      stopping.abort()
      whenFinished()
    }
    emit('end', endOf(playback))
  })

  function stop() {
    if (stopping.signal.aborted) return
    playback = onStop(playback)
    stopping.abort()
  }

  return { on, stop }
}
