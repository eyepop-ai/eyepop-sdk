import type { Context } from './context.ts'
import { endOf, newPlayback, onDrop, onMessage, onStop } from './playback.ts'
import type { Message } from './protocol.generated.ts'
import type { Tries } from './retry.ts'
import { withEvents } from './run-events.ts'
import type { Connection } from './socket.ts'
import type { Media, Run } from './types.ts'

export interface Player {
  connect(): Connection
  whenFinished(): void
}

export type Retries = (start: () => Promise<{ ended: Promise<void> }>, context: Context, tries: Tries) => Promise<void>

export function runMedia(media: Media, retries: Retries, { connect, whenFinished }: Player): Run {
  const stopping = new AbortController()
  let playback = newPlayback

  function receive(message: Message): boolean {
    const step = onMessage(playback, message, media)
    playback = step.playback
    if (step.status) emit('status', step.status)
    if (step.result) emit('result', step.result)
    return message.type === 'end'
  }

  async function start(connection: Connection, id: string): Promise<{ ended: Promise<void> }> {
    const socket = await connection.socket()
    if (stopping.signal.aborted) throw stopping.signal.reason
    const over = new AbortController()
    stopping.signal.addEventListener('abort', () => socket.send({ type: 'stopSource', id }), { signal: over.signal })
    const started = Promise.withResolvers<void>()
    const ended = socket
      .ask({ type: 'setSource', id, url: media }, (message) => {
        if (message.type === 'start') started.resolve()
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
    const id = connection.newSourceId()
    const tries: Tries = {
      stop: stopping.signal,
      onRetry: (error, retryInMs) => emit('status', { state: 'retrying', error, retryInMs }),
    }
    return retries(() => start(connection, id), connection.context, tries)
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

function aborted(signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => signal.addEventListener('abort', () => resolve(), { once: true }))
}
