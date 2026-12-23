import type { ResolvedConfig } from './config.ts'
import { EyePopError, refusal } from './error.ts'

export async function exchangeCredential(fetch: typeof globalThis.fetch, config: ResolvedConfig): Promise<string> {
  const { exchangeUrl, credential, accountUuid } = config
  if (!credential) throw new EyePopError('missing_api_key', 'set EYEPOP_API_KEY, or pass an apiKey or a jwt')

  const url = new URL('/v1/auth/authenticate', exchangeUrl)
  if (accountUuid) url.searchParams.set('account_uuid', accountUuid)

  const response = await fetch(url, { method: 'POST', headers: { Authorization: `Bearer ${credential}` } })
  if (!response.ok) {
    const { error, message } = await response.json().catch(() => ({}))
    throw refusal(response.status, error?.code, error?.message ?? message)
  }

  const { access_token } = await response.json()
  return access_token
}
