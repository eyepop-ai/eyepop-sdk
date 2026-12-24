import { firstWaitUpToMs, longestWaitMs } from './constants.ts'
import type { Context } from './context.ts'
import { EyePopError } from './error.ts'
import { AskedToWait } from './http.ts'

/** How a run stops its tries, and hears of each wait between them. */
export interface Tries {
  stop: AbortSignal
  onRetry(error: EyePopError, retryInMs: number): void
  countsFromFirstFailure?: boolean
}

/** Runs `attempt` again after a temporary failure, until it succeeds or the next wait would pass `timeoutMs`. */
export async function retrying<Value>(
  attempt: () => Promise<Value>,
  { now, random, timeoutMs }: Pick<Context, 'now' | 'random' | 'timeoutMs'>,
  { stop, onRetry, countsFromFirstFailure }: Tries,
): Promise<Value> {
  let giveUpAt = countsFromFirstFailure ? undefined : now() + timeoutMs
  for (let failures = 0; ; failures++) {
    try {
      return await attempt()
    } catch (thrown) {
      const { error, waitMs: askedMs } = thrown instanceof AskedToWait ? thrown : { error: thrown, waitMs: 0 }
      if (!isTemporary(error)) throw error
      giveUpAt ??= now() + timeoutMs
      const waitMs = Math.max(randomWait(failures, random), askedMs)
      if (now() + waitMs > giveUpAt) throw error
      onRetry(error, waitMs)
      await sleep(waitMs, stop)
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

const temporaryCodes = [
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
]

async function sleep(milliseconds: number, stop: AbortSignal): Promise<void> {
  if (stop.aborted) return
  return new Promise((resolve) => {
    const wake = () => {
      clearTimeout(timer)
      stop.removeEventListener('abort', wake)
      resolve()
    }
    const timer = setTimeout(wake, milliseconds)
    stop.addEventListener('abort', wake, { once: true })
  })
}
