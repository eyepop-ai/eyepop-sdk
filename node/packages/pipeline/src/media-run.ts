import { withObjects } from './clients/pipeline-api.ts'
import { within } from './http.ts'
import type { Message } from './protocol.generated.ts'
import { retrying } from './retry.ts'
import { withEvents } from './run-events.ts'
import type { Connection, Socket } from './socket.ts'
import type { Media, Run } from './types.ts'

export function runMedia(media: Media, connect: () => Connection, whenFinished: () => void): Run {
  const stopping = new AbortController()
  let playing: { socket: Socket; id: string } | undefined
  let started = false
  let unitsOfEarlierConnections = 0
  let unitsOfThisConnection = 0

  function computeUnits(): number {
    return (unitsOfEarlierConnections + unitsOfThisConnection) / 1000
  }

  function receive(message: Message): boolean {
    if (stopping.signal.aborted) return message.type === 'end'
    if (message.type === 'start') started = true
    if (message.type === 'usage' || message.type === 'end') {
      unitsOfThisConnection = message.milliComputeUnits ?? unitsOfThisConnection
    }
    if (message.type === 'prediction') {
      const predictions = [withObjects(message.prediction)]
      emit('result', { source: media, predictions, computeUnits: computeUnits() })
    }
    return message.type === 'end'
  }

  async function play(): Promise<void> {
    const connection = connect()
    const id = connection.newSourceId()

    async function playOnce(remainingMs: number, succeeded: () => void): Promise<void> {
      unitsOfEarlierConnections += unitsOfThisConnection
      unitsOfThisConnection = 0
      const socket = await within(remainingMs, connection.socket())
      if (stopping.signal.aborted) return
      playing = { socket, id }
      try {
        await socket.ask({ type: 'setSource', id, url: media }, (message) => {
          if (message.type === 'start') succeeded()
          return receive(message)
        })
      } finally {
        playing = undefined
      }
    }

    const mayPlayOn = () => isLive(media) || !started
    await retrying(connection.budget, stopping.signal, playOnce, mayPlayOn)
  }

  const { on, emit } = withEvents(async (): Promise<void> => {
    try {
      await Promise.race([play(), aborted(stopping.signal)])
    } finally {
      stopping.abort()
      whenFinished()
    }
    emit('end', { computeUnits: computeUnits() })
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
