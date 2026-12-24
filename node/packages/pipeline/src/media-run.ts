import { withObjects } from './clients/pipeline-api.ts'
import { firstReconnectDelayMs, longestReconnectDelayMs } from './constants.ts'
import { EyePopError } from './error.ts'
import type { Message } from './protocol.generated.ts'
import { withEvents } from './run-events.ts'
import type { Connection, Socket } from './socket.ts'
import type { Media, Run } from './types.ts'

export function runMedia(media: Media, connect: () => Connection, whenFinished: () => void): Run {
  const stopping = new AbortController()
  let playing: { socket: Socket; id: string } | undefined
  let started = false
  let failedAttempts = 0
  let failingSince = 0
  let unitsOfEarlierConnections = 0
  let unitsOfThisConnection = 0

  function computeUnits(): number {
    return (unitsOfEarlierConnections + unitsOfThisConnection) / 1000
  }

  function receive(message: Message): boolean {
    if (stopping.signal.aborted) return message.type === 'end'
    if (message.type === 'start') {
      started = true
      failedAttempts = 0
    }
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
    let connected = false
    while (!stopping.signal.aborted) {
      try {
        const socket = await connection.socket()
        if (stopping.signal.aborted) return
        connected = true
        playing = { socket, id }
        return await socket.ask({ type: 'setSource', id, url: media }, receive)
      } catch (error) {
        playing = undefined
        const canPlayOn = isLive(media) || !started
        if (!connected || !canPlayOn || !isPassing(error)) throw error

        if (failedAttempts === 0) failingSince = Date.now()
        const remainingMs = failingSince + connection.timeoutMs - Date.now()
        if (remainingMs <= 0) throw error
        unitsOfEarlierConnections += unitsOfThisConnection
        unitsOfThisConnection = 0
        await sleep(Math.min(reconnectDelay(failedAttempts++), remainingMs), stopping.signal)
      }
    }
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

const passingCodes = ['connection_failed', 'overloaded', 'shutting_down', 'rate_limited', 'internal_error']

function isPassing(error: unknown): boolean {
  return error instanceof EyePopError && passingCodes.includes(error.code)
}

function reconnectDelay(failedAttempts: number): number {
  return Math.min(firstReconnectDelayMs * 2 ** failedAttempts, longestReconnectDelayMs)
}

function aborted(signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => signal.addEventListener('abort', () => resolve(), { once: true }))
}

async function sleep(milliseconds: number, signal: AbortSignal): Promise<void> {
  if (signal.aborted) return
  return new Promise((resolve) => {
    const wake = () => {
      clearTimeout(timer)
      signal.removeEventListener('abort', wake)
      resolve()
    }
    const timer = setTimeout(wake, milliseconds)
    signal.addEventListener('abort', wake, { once: true })
  })
}
