import { firstRetryDelayMs, longestRetryDelayMs } from './constants.ts'
import type { Context } from './context.ts'
import { EyePopError } from './error.ts'
import { HttpRefusal } from './http.ts'

export type Budget = Pick<Context, 'now' | 'random' | 'timeoutMs'>

/** Runs `attempt` again while it fails for a passing reason. A success it reports starts the budget afresh. */
export async function retrying<Value>(
  { now, random, timeoutMs }: Budget,
  signal: AbortSignal,
  attempt: (remainingMs: number, succeeded: () => void) => Promise<Value>,
  mayTryAgain: () => boolean = () => true,
): Promise<Value> {
  let deadline: number | undefined = now() + timeoutMs
  let remainingMs = timeoutMs
  let failures = 0
  const succeeded = () => {
    deadline = undefined
    failures = 0
  }

  while (true) {
    try {
      return await attempt(remainingMs, succeeded)
    } catch (error) {
      if (!isPassing(error) || !mayTryAgain()) throw error

      deadline ??= now() + timeoutMs
      const longestMs = Math.min(firstRetryDelayMs * 2 ** failures++, longestRetryDelayMs)
      const askedMs = error instanceof HttpRefusal ? error.retryAfterMs : 0
      const waitMs = Math.max(random() * longestMs, askedMs)
      if (now() + waitMs >= deadline) throw error

      await sleep(waitMs, signal)
      remainingMs = deadline - now()
      if (signal.aborted || remainingMs <= 0) throw error
    }
  }
}

const passingCodes = ['connection_failed', 'overloaded', 'shutting_down', 'pipeline_start_failed', 'rate_limited']
const passingStatuses = [502, 503, 504]

function isPassing(error: unknown): boolean {
  if (error instanceof HttpRefusal && passingStatuses.includes(error.status)) return true
  return error instanceof EyePopError && passingCodes.includes(error.code)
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
