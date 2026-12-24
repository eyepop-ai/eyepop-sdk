import { withObjects } from './clients/pipeline-api.ts'
import type { Message } from './protocol.generated.ts'
import { retrying, type Tries } from './retry.ts'
import { withEvents } from './run-events.ts'
import type { Connection, Socket } from './socket.ts'
import type { Media, Run, RunEvents } from './types.ts'

export function runMedia(media: Media, connect: () => Connection, whenFinished: () => void): Run {
  const stopping = new AbortController()
  let playing: { socket: Socket; id: string } | undefined
  let unitsOfEarlierConnections = 0
  let unitsOfThisConnection = 0
  let reason: RunEvents['end']['reason'] = 'stopped'

  function computeUnits(): number {
    return (unitsOfEarlierConnections + unitsOfThisConnection) / 1000
  }

  function receive(message: Message): boolean {
    if (stopping.signal.aborted) return message.type === 'end'
    if (message.type === 'usage' || message.type === 'end') {
      unitsOfThisConnection = message.milliComputeUnits ?? unitsOfThisConnection
    }
    if (message.type === 'end' && message.reason !== 'error') reason = message.reason
    if (message.type === 'status') {
      const { type, id, ...status } = message
      emit('status', status)
    }
    if (message.type === 'prediction') {
      const predictions = [withObjects(message.prediction)]
      emit('result', { source: media, predictions, computeUnits: computeUnits() })
    }
    return message.type === 'end'
  }

  async function start(connection: Connection, id: string): Promise<{ ended: Promise<void> }> {
    const socket = await connection.socket()
    if (stopping.signal.aborted) throw stopping.signal.reason
    playing = { socket, id }
    const started = Promise.withResolvers<void>()
    const ended = socket.ask({ type: 'setSource', id, url: media }, (message) => {
      if (message.type === 'start') started.resolve()
      return receive(message)
    })
    await Promise.race([started.promise, ended])
    return { ended }
  }

  async function startAndPlay(connection: Connection, id: string): Promise<void> {
    const { ended } = await start(connection, id)
    try {
      await ended
    } catch (error) {
      unitsOfEarlierConnections += unitsOfThisConnection
      unitsOfThisConnection = 0
      throw error
    }
  }

  async function play(): Promise<void> {
    const connection = connect()
    const id = connection.newSourceId()
    const tries: Tries = {
      stop: stopping.signal,
      onRetry: (error, retryInMs) => emit('status', { state: 'retrying', error, retryInMs }),
    }
    if (isLive(media)) {
      return retrying(() => startAndPlay(connection, id), { ...connection.context, timeoutMs: Infinity }, tries)
    }
    const { ended } = await retrying(() => start(connection, id), connection.context, tries)
    return ended
  }

  const { on, emit } = withEvents(async (): Promise<void> => {
    try {
      await Promise.race([play(), aborted(stopping.signal)])
    } finally {
      stopping.abort()
      whenFinished()
    }
    emit('end', { computeUnits: computeUnits(), reason })
  })

  function stop() {
    if (stopping.signal.aborted) return
    stopping.abort()
    playing?.socket.send({ type: 'stopSource', id: playing.id })
  }

  return { on, stop }
}

function isLive(media: Media): boolean {
  return /^(rtsp|rtmp)s?:/i.test(media)
}

function aborted(signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => signal.addEventListener('abort', () => resolve(), { once: true }))
}
