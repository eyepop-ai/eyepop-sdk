import { paths, renewTokenEarlyMs } from '../constants.ts'
import type { Context } from '../context.ts'
import { EyePopError } from '../error.ts'
import { answerOf, post, refusalOf } from './http.ts'

interface Token {
  value: string
  renewAt: number
}

export type ComputeApi = ReturnType<typeof createComputeApi>

export function createComputeApi(context: Context) {
  let latest: Promise<Token> | undefined

  function exchange(): Promise<Token> {
    latest = exchangeCredential(context)
    latest.catch(forgetToken)
    return latest
  }

  function forgetToken() {
    latest = undefined
  }

  async function token(): Promise<string> {
    const { value, renewAt } = await (latest ?? exchange())
    return Date.now() < renewAt ? value : (await exchange()).value
  }

  return { token, forgetToken }
}

async function exchangeCredential({ fetch, authUrl, credential, accountUuid }: Context): Promise<Token> {
  if (!credential) throw new EyePopError('missing_api_key')
  // fetch prints the whole key when it refuses a header with a line break.
  if (/\s/.test(credential)) throw new EyePopError('unauthorized')

  const url = new URL(paths.exchange, authUrl)
  if (accountUuid) url.searchParams.set('account_uuid', accountUuid)

  const response = await post(fetch, url, credential)
  if (!response.ok) {
    const { message } = await refusalOf(response)
    throw new EyePopError(refusalCodes[response.status] ?? 'internal_error', message)
  }

  const { access_token, expires_in } = await answerOf<ExchangeAnswer>(response)
  return { value: access_token, renewAt: Date.now() + expires_in * 1000 - renewTokenEarlyMs }
}

const refusalCodes: Record<number, string> = {
  400: 'account_required',
  401: 'unauthorized',
  403: 'forbidden',
  429: 'rate_limited',
  503: 'overloaded',
}

interface ExchangeAnswer {
  access_token: string
  expires_in: number
}
