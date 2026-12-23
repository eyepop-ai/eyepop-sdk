import { accountOf, authUrl, type Config, credentialOf } from './config'
import { EyePopError } from './error'
import { post } from './request'

interface Token {
  value: string
  renewAt: number
}

const RENEW_EARLY_MS = 60_000

const tokens = new Map<string, Token>()

/** Trades the API key or the user's login for the token the pipeline API takes, and keeps it until it runs out. */
export async function tokenFor(config: Config): Promise<string> {
  const credential = credentialOf(config)
  if (!credential) throw new EyePopError('missing_api_key', 'set EYEPOP_API_KEY, or pass an apiKey or a jwt')

  const account = accountOf(config)
  const key = JSON.stringify([credential, account])
  const saved = tokens.get(key)
  if (saved && Date.now() < saved.renewAt) return saved.value

  const token = await exchange(credential, account)
  tokens.set(key, token)
  return token.value
}

async function exchange(credential: string, account?: string): Promise<Token> {
  const url = new URL('/v1/auth/authenticate', authUrl())
  if (account) url.searchParams.set('account_uuid', account)

  const response = await post(url, credential)
  const answer = await response.json().catch(() => ({}))
  if (!response.ok) {
    // `error` is an object for a bad credential, and plain text for an account problem.
    const reason = answer.error?.message ?? answer.error ?? `signing in failed (${response.status})`
    throw new EyePopError('sign_in_failed', reason)
  }

  return { value: answer.access_token, renewAt: Date.now() + answer.expires_in * 1000 - RENEW_EARLY_MS }
}
