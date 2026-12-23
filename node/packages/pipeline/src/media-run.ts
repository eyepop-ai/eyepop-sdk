import { type Media, type Result, withObjects } from './clients/pipeline-api.ts'
import { firstReconnectDelayMs, longestReconnectDelayMs } from './constants.ts'
import { EyePopError } from './error.ts'
import type { Message } from './protocol.ts'
import type { Connection, Socket } from './socket.ts'

export interface Run {
  on(event: 'result', callback: (result: Result) => void): Run
  on(event: 'end', callback: (total: { computeUnits: number }) => void): Run
  on(event: 'error', callback: (error: EyePopError) => void): Run
  stop(): void
}

interface Callbacks {
  result: ((result: Result) => void)[]
  end: ((total: { computeUnits: number }) => void)[]
  error: ((error: EyePopError) => void)[]
}

export function runMedia(media: Media, connection: Connection, timeoutMs: number, whenFinished: () => void): Run {
  const callbacks: Callbacks = { result: [], end: [], error: [] }
  const id = connection.newSourceId()
  const stopping = Promise.withResolvers<void>()
  let stopped = false
  let playingOn: Socket | undefined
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
      const result = { source: media, predictions, computeUnits: computeUnits() }
      for (const callback of callbacks.result) callback(result)
    }
    return message.type === 'end'
  }

  async function play(): Promise<void> {
    let connected = false
    while (!stopped) {
      try {
        const socket = await connection.socket()
        if (stopped) return
        connected = true
        playingOn = socket
        return await socket.ask({ type: 'setSource', id, url: media }, receive)
      } catch (error) {
        playingOn = undefined
        const canPlayOn = isLive(media) || !started
        if (!connected || !canPlayOn || !isPassing(error)) throw error

        if (failedAttempts === 0) failingSince = Date.now()
        if (Date.now() - failingSince >= timeoutMs) throw error
        unitsBefore += unitsNow
        unitsNow = 0
        await sleep(reconnectDelay(failedAttempts++), stopping.promise)
      }
    }
  }

  function fail(error: EyePopError) {
    if (callbacks.error.length === 0) throw error
    for (const callback of callbacks.error) callback(error)
  }

  function end() {
    for (const callback of callbacks.end) callback({ computeUnits: computeUnits() })
  }

  Promise.race([play(), stopping.promise])
    .finally(() => {
      stopped = true
      whenFinished()
    })
    .then(end, fail)

  const run: Run = {
    on(event: keyof Callbacks, callback: Callbacks[keyof Callbacks][number]) {
      ;(callbacks[event] as (typeof callback)[]).push(callback)
      return run
    },
    stop() {
      if (stopped) return
      stopped = true
      playingOn?.send({ type: 'stopSource', id })
      stopping.resolve()
    },
  }
  return run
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
