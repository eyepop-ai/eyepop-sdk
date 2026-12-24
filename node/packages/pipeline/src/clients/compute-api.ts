import { accountClaim, paths, renewTokenEarlyMs, requestTimeoutMs } from '../constants.ts'
import type { Context } from '../context.ts'
import { EyePopError } from '../error.ts'
import { answerOf, post, refusalOf, within } from '../http.ts'

interface Token {
  value: string
  renewAt: number
}

export interface TokenStore {
  token(context: Context, refused?: string): Promise<string>
}

export function createTokenStore(): TokenStore {
  const exchanges = new Map<string, Promise<Token>>()

  function exchangeUnlessReplaced(key: string, context: Context, stale?: Promise<Token>): Promise<Token> {
    const current = exchanges.get(key)
    if (current && current !== stale) return current

    const next = exchangeCredential({ ...context, requestTimeoutMs })
    exchanges.set(key, next)
    return next
  }

  async function waitFor(key: string, exchanged: Promise<Token>, { requestTimeoutMs }: Context): Promise<Token> {
    try {
      return await within(requestTimeoutMs, exchanged)
    } catch (error) {
      if (exchanges.get(key) === exchanged) exchanges.delete(key)
      throw error
    }
  }

  async function token(context: Context, refused?: string): Promise<string> {
    const key = JSON.stringify([context.credential, context.accountUuid, context.authUrl])
    const held = exchangeUnlessReplaced(key, context)
    const { value, renewAt } = await waitFor(key, held, context)
    if (value !== refused && context.now() < renewAt) return value

    return (await waitFor(key, exchangeUnlessReplaced(key, context, held), context)).value
  }

  return { token }
}

async function exchangeCredential(context: Context): Promise<Token> {
  const { authUrl, credential, accountUuid, now } = context
  if (namesAnAccount(credential)) return { value: credential, renewAt: Infinity }

  const url = new URL(paths.exchange, authUrl)
  if (accountUuid) url.searchParams.set('account_uuid', accountUuid)

  const response = await post(context, url, credential)
  if (!response.ok) throw await refusalOf(response)

  const { access_token, expires_in } = await answerOf<ExchangeAnswer>(response)
  if (!access_token || !expires_in) throw new EyePopError('unexpected_answer')
  return { value: access_token, renewAt: now() + expires_in * 1000 - renewTokenEarlyMs }
}

function namesAnAccount(credential: string): boolean {
  const payload = credential.split('.')[1] ?? ''
  try {
    return Boolean(JSON.parse(atob(payload.replaceAll('-', '+').replaceAll('_', '/')))[accountClaim])
  } catch {
    return false
  }
}

interface ExchangeAnswer {
  access_token: string
  expires_in: number
}
