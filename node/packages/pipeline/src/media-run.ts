import { aborted } from './abort.ts'
import { type Connection, closeConnection, socketOf } from './connection.ts'
import type { Context } from './context.ts'
import { EyePopError } from './error.ts'
import { fileAt, pathOf } from './local-file.ts'
import type { Playable } from './playable.ts'
import { endOf, newPlayback, onDrop, onMessage, onStop, type Playback } from './playback.ts'
import type { Message } from './protocol.generated.ts'
import type { Tries } from './retry.ts'
import { emit, type Listeners, listenerFor, newListeners, reported } from './run-events.ts'
import { quit } from './socket.ts'
import { playSource, type SourcePlay } from './source-play.ts'
import type { Run } from './types.ts'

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

function receive({ media, listeners, state }: MediaRun, message: Message): void {
  const step = onMessage(state.playback, message, media.source)
  state.playback = step.playback
  if (step.status) emit(listeners, 'status', step.status)
  if (step.result) emit(listeners, 'result', step.result)
}

async function start(
  mediaRun: MediaRun,
  connection: Connection,
  origin: string | Blob,
): Promise<{ ended: Promise<void> }> {
  const { media, state } = mediaRun
  const socket = await socketOf(connection)
  const urlOrUpload = originOf(origin)
  const play: SourcePlay = {
    kind: 'media',
    socket,
    setSource: { ...media.options, type: 'setSource', id: sourceId, ...urlOrUpload },
    file: typeof origin === 'string' ? undefined : origin,
    onMessage: (message) => receive(mediaRun, message),
  }
  try {
    const { ended } = await playSource(play, connection.context, state.stopping.signal)
    return {
      ended: ended.catch((error) => {
        state.playback = onDrop(state.playback)
        throw error
      }),
    }
  } catch (error) {
    if (error instanceof EyePopError && error.code === 'timed_out') quit(socket)
    throw error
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
