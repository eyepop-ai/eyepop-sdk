import type { Settings } from './config.ts'
import { EyePopError, errorFrom } from './error.ts'

export async function signIn(fetch: typeof globalThis.fetch, settings: Settings): Promise<string> {
  const { authUrl, credential, accountUuid } = settings
  if (!credential) throw new EyePopError('missing_api_key', 'set EYEPOP_API_KEY, or pass an apiKey or a jwt')

  const url = new URL('/v1/auth/authenticate', authUrl)
  if (accountUuid) url.searchParams.set('account_uuid', accountUuid)

  const response = await fetch(url, { method: 'POST', headers: { Authorization: `Bearer ${credential}` } })
  if (!response.ok) throw await errorFrom(response)

  const { access_token } = await response.json()
  return access_token
}
