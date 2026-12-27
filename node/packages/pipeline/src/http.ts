import type { Context } from './context.ts'
import { type ErrorCode, EyePopError } from './error.ts'
import { AskedToWait } from './retry.ts'

export async function post(
  { fetch, requestTimeoutMs }: Context,
  url: URL,
  bearer: string,
  body: FormData | null = null,
): Promise<Response> {
  const headers = headersOrUnauthorized(bearer)
  return fetch(url, { method: 'POST', headers, body, signal: AbortSignal.timeout(requestTimeoutMs) }).catch(throwLost)
}

function headersOrUnauthorized(bearer: string): Headers {
  try {
    return new Headers({ Authorization: `Bearer ${bearer}` })
  } catch {
    throw new EyePopError('unauthorized')
  }
}

function throwLost(cause: unknown): never {
  const timedOut = cause instanceof Error && cause.name === 'TimeoutError'
  throw new EyePopError(timedOut ? 'timed_out' : 'connection_failed', undefined, cause)
}

export async function answerOf<Answer>(response: Response): Promise<Partial<Answer>> {
  const text = await response.text().catch(throwLost)
  try {
    return JSON.parse(text) ?? {}
  } catch (cause) {
    throw new EyePopError('unexpected_answer', undefined, cause)
  }
}

export async function refusalOf(response: Response): Promise<Error> {
  const { pipelineApiCode, message } = refusalIn(await response.text().catch(throwLost))
  const error = new EyePopError(pipelineApiCode ?? codeOf(response.status), message)
  const waitMs = Number(response.headers.get('Retry-After')) * 1000
  return waitMs > 0 ? new AskedToWait(error, waitMs) : error
}

function refusalIn(text: string): { pipelineApiCode?: string; message: string | undefined } {
  try {
    const { error, message } = JSON.parse(text)
    if (isCode(error)) return { pipelineApiCode: error, message: wordsIn(message) }
    return { message: wordsIn(message ?? error?.message ?? text) }
  } catch {
    return { message: text }
  }
}

const wordsIn = (value: unknown): string | undefined => (typeof value === 'string' ? value : undefined)

const isCode = (value: unknown): value is string => typeof value === 'string' && /^[a-z][a-z0-9_]*$/.test(value)

const codeOf = (status: number): ErrorCode =>
  statusCodes[status] ?? (status < 500 ? 'invalid_request' : 'internal_error')

const statusCodes: Record<number, ErrorCode> = {
  400: 'account_required',
  401: 'unauthorized',
  403: 'forbidden',
  429: 'rate_limited',
  502: 'connection_failed',
  503: 'overloaded',
  504: 'connection_failed',
}
