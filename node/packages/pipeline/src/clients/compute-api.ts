import { accountClaim, paths, renewTokenEarlyMs, requestTimeoutMs } from '../constants.ts'
import type { Context } from '../context.ts'
import { EyePopError } from '../error.ts'
import { answerOf, post, refusalOf, within } from '../http.ts'

interface Token {
  value: string
  renewAt: number
}

interface Exchange {
  token: Promise<Token>
  /** `Infinity` while the exchange is pending, so that it is never dropped. */
  renewAt: number
}

export interface TokenStore {
  token(context: Context, refused?: string): Promise<string>
  /** How many tokens are held or being exchanged. */
  readonly size: number
}

export function createTokenStore(): TokenStore {
  const exchanges = new Map<string, Exchange>()

  function exchangeUnlessReplaced(key: string, context: Context, stale?: Exchange): Exchange {
    const current = exchanges.get(key)
    if (current && current !== stale) return current

    const next: Exchange = { token: exchangeCredential({ ...context, requestTimeoutMs }), renewAt: Infinity }
    next.token.then(
      ({ renewAt }) => {
        next.renewAt = renewAt
      },
      () => {},
    )
    exchanges.set(key, next)
    return next
  }

  async function waitFor(key: string, exchange: Exchange, { requestTimeoutMs }: Context): Promise<Token> {
    try {
      return await within(requestTimeoutMs, exchange.token)
    } catch (error) {
      if (exchanges.get(key) === exchange) exchanges.delete(key)
      throw error
    }
  }

  // The key asked for stays, so that the calls that find it expired share its renewal.
  function dropExpired(asked: string, now: number) {
    for (const [key, { renewAt }] of exchanges) {
      if (key !== asked && renewAt <= now) exchanges.delete(key)
    }
  }

  async function token(context: Context, refused?: string): Promise<string> {
    if (namesAnAccount(context.credential)) return context.credential

    const key = JSON.stringify([context.credential, context.accountUuid, context.authUrl])
    dropExpired(key, context.now())
    const held = exchangeUnlessReplaced(key, context)
    const { value, renewAt } = await waitFor(key, held, context)
    if (value !== refused && context.now() < renewAt) return value

    return (await waitFor(key, exchangeUnlessReplaced(key, context, held), context)).value
  }

  return {
    token,
    get size() {
      return exchanges.size
    },
  }
}

async function exchangeCredential(context: Context): Promise<Token> {
  const { authUrl, credential, accountUuid, now } = context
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
