import { aborted } from './abort.ts'
import { type Connection, closeConnection, socketOf } from './connection.ts'
import type { Context } from './context.ts'
import { EyePopError } from './error.ts'
import { fileAt, pathOf } from './local-file.ts'
import type { Playable } from './playable.ts'
import { endOf, newPlayback, onDrop, onMessage, onStop, type Playback } from './playback.ts'
import type { Message } from './protocol.generated.ts'
import type { Tries } from './retry.ts'
import type { Played, Report } from './run-stream.ts'
import { quit } from './socket.ts'
import { playSource, type SourcePlay } from './source-play.ts'
import type { RunEvents } from './types.ts'

const sourceId = 'source-1'
const untypedVideo = 'video/*'

type PlayableMedia = Extract<Playable, { kind: 'video' | 'livestream' }>

export interface Player {
  connect(): Connection
  onFailure?(soFar: Pick<RunEvents['end'], 'computeUnits' | 'droppedFrames'>): void
}

export type Retries = (start: () => Promise<{ ended: Promise<void> }>, context: Context, tries: Tries) => Promise<void>

interface MediaRun {
  readonly media: PlayableMedia
  readonly retries: Retries
  readonly report: Report
  readonly stop: AbortSignal
  readonly state: { playback: Playback }
}

export async function playMedia(
  media: PlayableMedia,
  retries: Retries,
  player: Player,
  report: Report,
  stop: AbortSignal,
): Promise<Played<void>> {
  const state = { playback: newPlayback }
  const mediaRun: MediaRun = { media, retries, report, stop, state }
  const ignoreLaterMessages = () => {
    state.playback = onStop(state.playback)
  }
  stop.addEventListener('abort', ignoreLaterMessages, { once: true })
  const connection = player.connect()
  try {
    const streaming = stream(mediaRun, connection)
    const stoppedByUser = aborted(stop)
    await Promise.race([streaming, stoppedByUser])
  } catch (error) {
    const soFar = endOf(state.playback)
    player.onFailure?.(soFar)
    throw error
  } finally {
    closeConnection(connection)
  }
  const end = endOf(state.playback)
  return { end, value: undefined }
}

function originOf(media: string | Blob) {
  return typeof media === 'string' ? { url: media } : { upload: { contentType: media.type || untypedVideo } }
}

function receive({ media, report, state }: MediaRun, message: Message): void {
  const step = onMessage(state.playback, message, media.source)
  state.playback = step.playback
  if (step.status) report('status', step.status)
  if (step.result) report('result', step.result)
}

async function start(
  mediaRun: MediaRun,
  connection: Connection,
  origin: string | Blob,
): Promise<{ ended: Promise<void> }> {
  const { media, stop, state } = mediaRun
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
    const { ended } = await playSource(play, connection.context, stop)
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

async function stream(mediaRun: MediaRun, connection: Connection): Promise<void> {
  const { media, retries, report, stop } = mediaRun
  const tries: Tries = {
    stop,
    onRetry: (error, retryInMs) => report('status', { state: 'retrying', error, retryInMs }),
    onStatus: (status) => report('status', status),
  }
  const path = typeof media.media === 'string' ? pathOf(media.media) : undefined
  const origin = path === undefined ? media.media : await fileAt(path, connection.context.readFile)
  stop.throwIfAborted()
  return retries(() => start(mediaRun, connection, origin), connection.context, tries)
}
