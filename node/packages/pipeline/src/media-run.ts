import { aborted } from './abort.ts'
import { type Connection, closeConnection, socketOf } from './connection.ts'
import type { Context } from './context.ts'
import type { EyePopError } from './error.ts'
import { fileAt, pathOf } from './local-file.ts'
import type { Playable } from './playable.ts'
import { endOf, newPlayback, onDrop, onMessage, onStop, type Playback } from './playback.ts'
import type { Command, Message } from './protocol.generated.ts'
import { type Tries, within } from './retry.ts'
import { emit, type Listeners, listenerFor, newListeners, reported } from './run-events.ts'
import { ask, quit, sendCommand } from './socket.ts'
import type { Run } from './types.ts'
import { advanceUpload, newUploader, type UploadEvent } from './upload.ts'

const sourceId = 'source-1'
const untypedVideo = 'video/*'

type PlayableMedia = Extract<Playable, { kind: 'video' | 'livestream' }>

export interface Player {
  connect(): Connection
  whenFinished(): void
}

export type Retries = (start: () => Promise<{ ended: Promise<void> }>, context: Context, tries: Tries) => Promise<void>

interface MediaRun {
  readonly media: PlayableMedia
  readonly retries: Retries
  readonly player: Player
  readonly listeners: Listeners
  readonly state: { playback: Playback; readonly stopping: AbortController }
}

export function runMedia(media: PlayableMedia, retries: Retries, player: Player): Run {
  const mediaRun: MediaRun = {
    media,
    retries,
    player,
    listeners: newListeners(),
    state: { playback: newPlayback, stopping: new AbortController() },
  }
  const playing = played(mediaRun)
  const finished = reported(mediaRun.listeners, playing)
  const on = listenerFor(mediaRun.listeners, finished)
  const stop = () => stopMedia(mediaRun)
  return { on, stop }
}

function originOf(media: string | Blob) {
  return typeof media === 'string' ? { url: media } : { upload: { contentType: media.type || untypedVideo } }
}

function receive({ media, listeners, state }: MediaRun, message: Message): boolean {
  const step = onMessage(state.playback, message, media.source)
  state.playback = step.playback
  if (step.status) emit(listeners, 'status', step.status)
  if (step.result) emit(listeners, 'result', step.result)
  return message.type === 'end'
}

async function start(
  mediaRun: MediaRun,
  connection: Connection,
  origin: string | Blob,
): Promise<{ ended: Promise<void> }> {
  const { media, state } = mediaRun
  const { stopping } = state
  const socket = await socketOf(connection)
  if (stopping.signal.aborted) throw stopping.signal.reason
  const over = new AbortController()
  const answered = Promise.withResolvers<void>()
  const uploaded = Promise.withResolvers<void>()
  const started = Promise.withResolvers<void>()
  if (typeof origin === 'string') uploaded.resolve()
  const uploader = typeof origin === 'string' ? undefined : newUploader(socket, sourceId, origin, uploaded.resolve)
  const advance = (event: UploadEvent) => {
    if (uploader) advanceUpload(uploader, event)
  }
  stopping.signal.addEventListener(
    'abort',
    () => {
      advance({ type: 'stopped' })
      sendCommand(socket, { type: 'stopSource', id: sourceId })
    },
    { signal: over.signal },
  )
  const urlOrUpload = originOf(origin)
  const setSourceCommand: Command = { ...media.options, type: 'setSource', id: sourceId, ...urlOrUpload }
  const sourceEnded = ask(socket, setSourceCommand, (message) => {
    answered.resolve()
    if (message.type === 'start') started.resolve()
    if (message.type === 'send' || message.type === 'credit' || message.type === 'end') advance(message)
    return receive(mediaRun, message)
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
      state.playback = onDrop(state.playback)
      throw error
    }),
  }
}

async function play(mediaRun: MediaRun): Promise<void> {
  const { media, retries, player, listeners, state } = mediaRun
  const { stopping } = state
  const connection = player.connect()
  stopping.signal.addEventListener('abort', () => closeConnection(connection), { once: true })
  const tries: Tries = {
    stop: stopping.signal,
    onRetry: (error, retryInMs) => emit(listeners, 'status', { state: 'retrying', error, retryInMs }),
    onStatus: (status) => emit(listeners, 'status', status),
  }
  const path = typeof media.media === 'string' ? pathOf(media.media) : undefined
  const origin = path === undefined ? media.media : await fileAt(path, connection.context.readFile)
  stopping.signal.throwIfAborted()
  return retries(() => start(mediaRun, connection, origin), connection.context, tries)
}

async function played(mediaRun: MediaRun): Promise<void> {
  const { player, listeners, state } = mediaRun
  const { stopping } = state
  try {
    const playing = play(mediaRun)
    const stoppedByUser = aborted(stopping.signal)
    await Promise.race([playing, stoppedByUser])
  } finally {
    stopping.abort()
    player.whenFinished()
  }
  const runEnd = endOf(state.playback)
  emit(listeners, 'end', runEnd)
}

function stopMedia({ state }: MediaRun): void {
  if (state.stopping.signal.aborted) return
  state.playback = onStop(state.playback)
  state.stopping.abort()
}
