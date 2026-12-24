import { accountClaim, paths, renewTokenEarlyMs, requestTimeoutMs } from '../constants.ts'
import type { Context } from '../context.ts'
import { EyePopError } from '../error.ts'
import { answerOf, post, refusalOf, within, withRetryAfter } from '../http.ts'

interface Token {
  value: string
  renewAt: number
}

export interface ComputeApi {
  token(context: Context, refused?: string): Promise<string>
}

export function createComputeApi(): ComputeApi {
  let latest: Promise<Token> | undefined

  function exchange(context: Context): Promise<Token> {
    latest = exchangeCredential({ ...context, requestTimeoutMs })
    return latest
  }

  async function waitFor(exchanged: Promise<Token>, { requestTimeoutMs }: Context): Promise<Token> {
    try {
      return await within(requestTimeoutMs, exchanged)
    } catch (error) {
      if (latest === exchanged) latest = undefined
      throw error
    }
  }

  async function token(context: Context, refused?: string): Promise<string> {
    const held = latest ?? exchange(context)
    const { value, renewAt } = await waitFor(held, context)
    if (value !== refused && Date.now() < renewAt) return value

    const startedByAnotherPhoto = latest !== held ? latest : undefined
    return (await waitFor(startedByAnotherPhoto ?? exchange(context), context)).value
  }

  return { token }
}

async function exchangeCredential(context: Context): Promise<Token> {
  const { authUrl, credential, accountUuid } = context
  if (namesAnAccount(credential)) return { value: credential, renewAt: Infinity }

  const url = new URL(paths.exchange, authUrl)
  if (accountUuid) url.searchParams.set('account_uuid', accountUuid)

  const response = await post(context, url, credential)
  if (!response.ok) {
    const { message } = await refusalOf(response)
    throw withRetryAfter(new EyePopError(refusalCodes[response.status] ?? 'internal_error', message), response)
  }

  const { access_token, expires_in } = await answerOf<ExchangeAnswer>(response)
  if (!access_token || !expires_in) throw new EyePopError('unexpected_answer')
  return { value: access_token, renewAt: Date.now() + expires_in * 1000 - renewTokenEarlyMs }
}

function namesAnAccount(credential: string): boolean {
  const payload = credential.split('.')[1] ?? ''
  try {
    return Boolean(JSON.parse(atob(payload.replaceAll('-', '+').replaceAll('_', '/')))[accountClaim])
  } catch {
    return false
  }
}

const refusalCodes: Record<number, string> = {
  400: 'account_required',
  401: 'unauthorized',
  403: 'forbidden',
  429: 'rate_limited',
  502: 'connection_failed',
  503: 'overloaded',
  504: 'connection_failed',
}

interface ExchangeAnswer {
  access_token: string
  expires_in: number
}
