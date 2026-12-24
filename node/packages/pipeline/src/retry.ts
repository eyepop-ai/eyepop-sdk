import { firstWaitUpToMs, longestWaitMs } from './constants.ts'
import type { Context } from './context.ts'
import { EyePopError } from './error.ts'

/** Runs `attempt` again after a temporary failure, until it succeeds or the next wait would pass `timeoutMs`. */
export async function retrying<Value>(
  attempt: () => Promise<Value>,
  { now, random, timeoutMs }: Pick<Context, 'now' | 'random' | 'timeoutMs'>,
  stop: AbortSignal,
): Promise<Value> {
  const giveUpAt = now() + timeoutMs
  for (let failures = 0; ; failures++) {
    try {
      return await attempt()
    } catch (error) {
      if (!isTemporary(error)) throw error
      const waitMs = waitAfter(failures, error, random)
      if (now() + waitMs > giveUpAt) throw error
      await sleep(waitMs, stop)
      if (stop.aborted) throw error
    }
  }
}

export function isTemporary(error: unknown): error is EyePopError {
  return error instanceof EyePopError && temporaryCodes.includes(error.code)
}

function waitAfter(failures: number, { retryAfterMs }: EyePopError, random: () => number): number {
  const upToMs = Math.min(firstWaitUpToMs * 2 ** failures, longestWaitMs)
  return Math.max(random() * upToMs, retryAfterMs)
}

const temporaryCodes = ['connection_failed', 'overloaded', 'shutting_down', 'pipeline_start_failed', 'rate_limited']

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
