import { aborted } from './abort.ts'
import { type Connection, closeConnection, socketOf } from './connection.ts'
import type { Context } from './context.ts'
import type { EyePopError } from './error.ts'
import { fileAt, pathOf } from './local-file.ts'
import type { Playable } from './playable.ts'
import { endOf, newPlayback, onDrop, onMessage, onStop } from './playback.ts'
import type { Command, Message } from './protocol.generated.ts'
import { type Tries, within } from './retry.ts'
import { withEvents } from './run-events.ts'
import { ask, quit, sendCommand } from './socket.ts'
import type { Run } from './types.ts'
import { createUploader } from './upload.ts'

const sourceId = 'source-1'
const untypedVideo = 'video/*'

type PlayableMedia = Extract<Playable, { kind: 'video' | 'livestream' }>

export interface Player {
  connect(): Connection
  whenFinished(): void
}

export type Retries = (start: () => Promise<{ ended: Promise<void> }>, context: Context, tries: Tries) => Promise<void>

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
    const socket = await socketOf(connection)
    if (stopping.signal.aborted) throw stopping.signal.reason
    const over = new AbortController()
    const answered = Promise.withResolvers<void>()
    const uploaded = Promise.withResolvers<void>()
    const started = Promise.withResolvers<void>()
    if (typeof origin === 'string') uploaded.resolve()
    const advanceUpload =
      typeof origin === 'string' ? () => {} : createUploader(socket, sourceId, origin, uploaded.resolve)
    stopping.signal.addEventListener(
      'abort',
      () => {
        advanceUpload({ type: 'stopped' })
        sendCommand(socket, { type: 'stopSource', id: sourceId })
      },
      { signal: over.signal },
    )
    const urlOrUpload = originOf(origin)
    const setSourceCommand: Command = { ...options, type: 'setSource', id: sourceId, ...urlOrUpload }
    const sourceEnded = ask(socket, setSourceCommand, (message) => {
      answered.resolve()
      if (message.type === 'start') started.resolve()
      if (message.type === 'send' || message.type === 'credit' || message.type === 'end') advanceUpload(message)
      return receive(message)
    }).finally(() => over.abort())
    const inOneTry = (work: Promise<unknown>) => {
      const workOrSourceEnd = Promise.race([work, sourceEnded])
      return within(connection.context, workOrSourceEnd).catch((error: EyePopError) => {
        if (error.code === 'timed_out') quit(socket)
        throw error
      })
    }
    await inOneTry(answered.promise)
    await Promise.race([started.promise, uploaded.promise, sourceEnded])
    await inOneTry(started.promise)
    return {
      ended: sourceEnded.catch((error) => {
        playback = onDrop(playback)
        throw error
      }),
    }
  }

  async function play(): Promise<void> {
    const connection = connect()
    stopping.signal.addEventListener('abort', () => closeConnection(connection), { once: true })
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
      const playing = play()
      const stoppedByUser = aborted(stopping.signal)
      await Promise.race([playing, stoppedByUser])
    } finally {
      stopping.abort()
      whenFinished()
    }
    const runEnd = endOf(playback)
    emit('end', runEnd)
  })

  function stop() {
    if (stopping.signal.aborted) return
    playback = onStop(playback)
    stopping.abort()
  }

  return { on, stop }
}
