import type { Context } from './context.ts'
import { EyePopError } from './error.ts'

export async function post(
  { fetch, requestTimeoutMs }: Context,
  url: URL,
  bearer: string,
  body: FormData | null = null,
): Promise<Response> {
  const headers = { Authorization: `Bearer ${bearer}` }
  return fetch(url, { method: 'POST', headers, body, signal: AbortSignal.timeout(requestTimeoutMs) }).catch(throwLost)
}

export async function within<Value>(timeoutMs: number, work: Promise<Value>): Promise<Value> {
  let timer: ReturnType<typeof setTimeout> | undefined
  const timeout = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new EyePopError('timed_out')), timeoutMs)
  })
  return Promise.race([work, timeout]).finally(() => clearTimeout(timer))
}

function throwLost(cause: unknown): never {
  const timedOut = cause instanceof Error && cause.name === 'TimeoutError'
  throw new EyePopError(timedOut ? 'timed_out' : 'connection_failed', cause)
}

export async function answerOf<Answer>(response: Response): Promise<Partial<Answer>> {
  const text = await response.text().catch(throwLost)
  try {
    return JSON.parse(text) ?? {}
  } catch (cause) {
    throw new EyePopError('unexpected_answer', cause)
  }
}

/** A refusal that came with the server's Retry-After. Only `retrying` sees it, and it passes on `error`. */
export class AskedToWait extends Error {
  readonly error: EyePopError
  readonly waitMs: number

  constructor(error: EyePopError, waitMs: number) {
    super(error.message)
    this.error = error
    this.waitMs = waitMs
  }
}

export function withRetryAfter(error: EyePopError, { headers }: Response): Error {
  const waitMs = Number(headers.get('Retry-After')) * 1000
  return waitMs > 0 ? new AskedToWait(error, waitMs) : error
}

export interface Refusal {
  code?: string
  message?: string
}

export async function refusalOf(response: Response): Promise<Refusal> {
  const text = await response.text().catch(throwLost)
  try {
    const { error, message } = JSON.parse(text)
    return typeof error === 'string' ? { code: error, message } : { code: error.code, message: error.message }
  } catch {
    return { message: text }
  }
}
