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
  readonly state: { readonly exchanges: Map<string, Exchange>; readonly refused: Map<string, string> }
}

export function newTokenStore(): TokenStore {
  return { state: { exchanges: new Map(), refused: new Map() } }
}

export async function tokenFor(store: TokenStore, context: Context): Promise<string> {
  const key = keyOf(context)
  dropExpiredExcept(store, key, context.now())
  const refused = store.state.refused.get(key)
  if (namesAnAccount(context.credential)) return unlessRefused(context.credential, refused)

  const held = exchangeUnlessReplaced(store, key, context)
  const { value, renewAt } = await waitFor(store, key, held, context)
  if (value !== refused && context.now() < renewAt) return value

  const renewed = exchangeUnlessReplaced(store, key, context, held)
  const renewedToken = await waitFor(store, key, renewed, context)
  return unlessRefused(renewedToken.value, refused)
}

export function refuseToken({ state }: TokenStore, context: Context, token: string): void {
  state.refused.set(keyOf(context), token)
}

export async function withToken(
  store: TokenStore,
  context: Context,
  send: (token: string) => Promise<Response>,
): Promise<Response> {
  const token = await tokenFor(store, context)
  const response = await send(token)
  if (response.status !== 401) return response
  refuseToken(store, context, token)
  const renewedToken = await tokenFor(store, context)
  return send(renewedToken)
}

function keyOf({ credential, accountUuid, authUrl }: Context): string {
  return JSON.stringify([credential, accountUuid, authUrl])
}

function unlessRefused(token: string, refused: string | undefined): string {
  if (token === refused) throw new EyePopError('unauthorized')
  return token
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
    if (key === keyInUse || renewAt > now) continue
    state.exchanges.delete(key)
    state.refused.delete(key)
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
