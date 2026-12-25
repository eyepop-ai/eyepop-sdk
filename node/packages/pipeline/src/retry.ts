import { firstWaitUpToMs, longestWaitMs } from './constants.ts'
import type { Context, Timers } from './context.ts'
import { type ErrorCode, EyePopError } from './error.ts'
import type { Status } from './types.ts'

export interface Tries {
  stop: AbortSignal
  onRetry(error: EyePopError, retryInMs: number): void
  onStatus(status: Status): void
}

export class AskedToWait extends Error {
  readonly error: EyePopError
  readonly waitMs: number

  constructor(error: EyePopError, waitMs: number) {
    super(error.message)
    this.error = error
    this.waitMs = waitMs
  }
}

export async function within<Value>(
  { timers, requestTimeoutMs }: Pick<Context, 'timers' | 'requestTimeoutMs'>,
  work: Promise<Value>,
): Promise<Value> {
  let timer: ReturnType<typeof setTimeout> | undefined
  const timeout = new Promise<never>((_, reject) => {
    timer = timers.setTimeout(() => reject(new EyePopError('timed_out')), requestTimeoutMs)
  })
  return Promise.race([work, timeout]).finally(() => timers.clearTimeout(timer))
}

export async function retrying<Value>(
  attempt: () => Promise<Value>,
  { now, random, timeoutMs, timers }: Pick<Context, 'now' | 'random' | 'timeoutMs' | 'timers'>,
  { stop, onRetry }: Tries,
): Promise<Value> {
  const giveUpAt = now() + timeoutMs
  for (let failures = 0; ; failures++) {
    try {
      return await attempt()
    } catch (thrown) {
      const { error, waitMs: askedMs } = thrown instanceof AskedToWait ? thrown : { error: thrown, waitMs: 0 }
      if (!isTemporary(error)) throw error
      const waitMs = Math.max(randomWait(failures, random), askedMs)
      if (now() + waitMs > giveUpAt) throw error
      onRetry(error, waitMs)
      await sleep(timers, waitMs, stop)
      if (stop.aborted) throw error
    }
  }
}

function isTemporary(error: unknown): error is EyePopError {
  return error instanceof EyePopError && temporaryCodes.includes(error.code)
}

function randomWait(failures: number, random: () => number): number {
  return random() * Math.min(firstWaitUpToMs * 2 ** failures, longestWaitMs)
}

const temporaryCodes: string[] = [
  'connection_failed',
  'timed_out',
  'rate_limited',
  'queue_full',
  'internal_error',
  'overloaded',
  'shutting_down',
  'pipeline_start_failed',
  'pipeline_stopped',
  'source_timeout',
  'asset_unavailable',
  'dataset_unavailable',
] satisfies ErrorCode[]

async function sleep(timers: Timers, milliseconds: number, stop: AbortSignal): Promise<void> {
  if (stop.aborted) return
  return new Promise((resolve) => {
    const wake = () => {
      timers.clearTimeout(timer)
      stop.removeEventListener('abort', wake)
      resolve()
    }
    const timer = timers.setTimeout(wake, milliseconds)
    stop.addEventListener('abort', wake, { once: true })
  })
}
