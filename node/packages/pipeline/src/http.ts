import type { Context } from './context.ts'
import { EyePopError } from './error.ts'

export async function post(
  { fetch, requestTimeoutMs }: Context,
  url: URL,
  bearer: string,
  body: FormData | null = null,
): Promise<Response> {
  const headers = authorization(bearer)
  return fetch(url, { method: 'POST', headers, body, signal: AbortSignal.timeout(requestTimeoutMs) }).catch(throwLost)
}

// Built before fetch, because fetch refuses a bad header with the same TypeError as a lost network.
// That TypeError quotes the whole header, key included, so it is never kept.
function authorization(bearer: string): Headers {
  try {
    return new Headers({ Authorization: `Bearer ${bearer}` })
  } catch {
    throw new EyePopError('unauthorized')
  }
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

/** The error a refused request gives, with the server's Retry-After. */
export async function refusalOf(response: Response): Promise<Error> {
  const { code, message } = refusalIn(await response.text().catch(throwLost))
  const error = new EyePopError(code ?? statusCodes[response.status] ?? 'internal_error', message)
  const waitMs = Number(response.headers.get('Retry-After')) * 1000
  return waitMs > 0 ? new AskedToWait(error, waitMs) : error
}

// The pipeline API names one of our codes. The auth server's codes, such as AUTH_001, are its own,
// so for it the status decides.
function refusalIn(text: string): { code?: string; message: string } {
  try {
    const { error, message } = JSON.parse(text)
    return typeof error === 'string' ? { code: error, message } : { message: error?.message ?? text }
  } catch {
    return { message: text }
  }
}

const statusCodes: Record<number, string> = {
  400: 'account_required',
  401: 'unauthorized',
  403: 'forbidden',
  429: 'rate_limited',
  502: 'connection_failed',
  503: 'overloaded',
  504: 'connection_failed',
}
