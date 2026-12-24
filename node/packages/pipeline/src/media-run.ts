import { type Media, withObjects } from './clients/pipeline-api.ts'
import { firstReconnectDelayMs, longestReconnectDelayMs } from './constants.ts'
import { EyePopError } from './error.ts'
import type { Message } from './protocol.ts'
import { type Run, withEvents } from './run-events.ts'
import type { Connection, Socket } from './socket.ts'

export function runMedia(media: Media, connect: () => Connection, whenFinished: () => void): Run {
  const stopping = Promise.withResolvers<void>()
  let stopped = false
  let playing: { socket: Socket; id: string } | undefined
  let started = false
  let failedAttempts = 0
  let failingSince = 0
  let unitsBefore = 0
  let unitsNow = 0

  function computeUnits(): number {
    return (unitsBefore + unitsNow) / 1000
  }

  function receive(message: Message): boolean {
    if (stopped) return message.type === 'end'
    if (message.type === 'start') {
      started = true
      failedAttempts = 0
    }
    if (message.type === 'usage' || message.type === 'end') unitsNow = message.milliComputeUnits ?? unitsNow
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
    while (!stopped) {
      try {
        const socket = await connection.socket()
        if (stopped) return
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
        unitsBefore += unitsNow
        unitsNow = 0
        await sleep(Math.min(reconnectDelay(failedAttempts++), remainingMs), stopping.promise)
      }
    }
  }

  const { on, emit } = withEvents(async (): Promise<void> => {
    try {
      await Promise.race([play(), stopping.promise])
    } finally {
      stopped = true
      whenFinished()
    }
    emit('end', { computeUnits: computeUnits() })
  })

  function stop() {
    if (stopped) return
    stopped = true
    playing?.socket.send({ type: 'stopSource', id: playing.id })
    stopping.resolve()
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

async function sleep(milliseconds: number, interrupted: Promise<void>): Promise<void> {
  let timer: ReturnType<typeof setTimeout> | undefined
  const elapsed = new Promise<void>((resolve) => {
    timer = setTimeout(resolve, milliseconds)
  })
  await Promise.race([elapsed, interrupted])
  clearTimeout(timer)
}
