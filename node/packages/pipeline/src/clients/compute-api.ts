import { accountClaim, paths, renewTokenEarlyMs, requestTimeoutMs } from '../constants.ts'
import type { Context } from '../context.ts'
import { EyePopError } from '../error.ts'
import { answerOf, post, refusalOf } from '../http.ts'
import { within } from '../retry.ts'

interface Token {
  value: string
  renewAt: number
}

interface Exchange {
  token: Promise<Token>
  renewAt: number
}

export interface TokenStore {
  readonly state: { readonly exchanges: Map<string, Exchange> }
}

export function newTokenStore(): TokenStore {
  return { state: { exchanges: new Map() } }
}

export async function tokenFor(store: TokenStore, context: Context, refused?: string): Promise<string> {
  const key = JSON.stringify([context.credential, context.accountUuid, context.authUrl])
  dropExpiredExcept(store, key, context.now())
  if (namesAnAccount(context.credential)) return context.credential

  const held = exchangeUnlessReplaced(store, key, context)
  const { value, renewAt } = await waitFor(store, key, held, context)
  if (value !== refused && context.now() < renewAt) return value

  const renewed = exchangeUnlessReplaced(store, key, context, held)
  const renewedToken = await waitFor(store, key, renewed, context)
  return renewedToken.value
}

function exchangeUnlessReplaced({ state }: TokenStore, key: string, context: Context, stale?: Exchange): Exchange {
  const current = state.exchanges.get(key)
  if (current && current !== stale) return current

  const exchangeContext = { ...context, requestTimeoutMs }
  const next: Exchange = { token: exchangeCredential(exchangeContext), renewAt: Infinity }
  next.token.then(
    ({ renewAt }) => {
      next.renewAt = renewAt
    },
    () => {},
  )
  state.exchanges.set(key, next)
  return next
}

async function waitFor({ state }: TokenStore, key: string, exchange: Exchange, context: Context): Promise<Token> {
  try {
    return await within(context, exchange.token)
  } catch (error) {
    if (state.exchanges.get(key) === exchange) state.exchanges.delete(key)
    throw error
  }
}

function dropExpiredExcept({ state }: TokenStore, keyInUse: string, now: number) {
  for (const [key, { renewAt }] of state.exchanges) {
    if (key !== keyInUse && renewAt <= now) state.exchanges.delete(key)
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
  const payloadBase64 = payload.replaceAll('-', '+').replaceAll('_', '/')
  try {
    const payloadJson = atob(payloadBase64)
    const claims = JSON.parse(payloadJson)
    return Boolean(claims[accountClaim])
  } catch {
    return false
  }
}

interface ExchangeAnswer {
  access_token: string
  expires_in: number
}
