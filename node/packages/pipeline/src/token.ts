import { paths, renewTokenEarlyMs } from './constants.ts'
import type { Context } from './context.ts'
import { EyePopError, refusal } from './error.ts'
import { post } from './post.ts'

interface Token {
  value: string
  renewAt: number
}

export function createTokenSource(context: Context) {
  let token: Token | undefined

  return async function currentToken(): Promise<string> {
    if (!token || Date.now() >= token.renewAt) token = await exchangeCredential(context)
    return token.value
  }
}

async function exchangeCredential({ fetch, authUrl, credential, accountUuid }: Context): Promise<Token> {
  if (!credential) throw new EyePopError('missing_api_key', 'set EYEPOP_API_KEY, or pass an apiKey or a jwt')

  const url = new URL(paths.exchange, authUrl)
  if (accountUuid) url.searchParams.set('account_uuid', accountUuid)

  const response = await post(fetch, url, credential)
  if (!response.ok) {
    const { error, message } = (await response.json().catch(() => ({}))) as ExchangeRefusal
    throw refusal(response.status, error?.code, error?.message ?? message)
  }

  const { access_token, expires_in } = (await response.json()) as ExchangeAnswer
  return { value: access_token, renewAt: Date.now() + expires_in * 1000 - renewTokenEarlyMs }
}

interface ExchangeAnswer {
  access_token: string
  expires_in: number
}

interface ExchangeRefusal {
  error?: { code?: string; message?: string }
  message?: string
}
