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
    const started = exchangeCredential(context)
    latest = started
    started.catch(() => {
      if (latest === started) latest = undefined
    })
    return started
  }

  async function token(refused?: string): Promise<string> {
    const held = latest ?? exchange()
    const { value, renewAt } = await held
    if (value !== refused && Date.now() < renewAt) return value

    const startedByAnotherPhoto = latest !== held ? latest : undefined
    return (await (startedByAnotherPhoto ?? exchange())).value
  }

  return { token }
}

async function exchangeCredential({ fetch, authUrl, credential, accountUuid }: Context): Promise<Token> {
  if (!credential) throw new EyePopError('missing_api_key')
  // fetch prints the whole key when it refuses it as a header.
  if (/[^\x21-\x7e]/.test(credential)) throw new EyePopError('unauthorized')

  const url = new URL(paths.exchange, authUrl)
  if (accountUuid) url.searchParams.set('account_uuid', accountUuid)

  const response = await post(fetch, url, credential)
  if (!response.ok) {
    const { message } = await refusalOf(response)
    throw new EyePopError(refusalCodes[response.status] ?? 'internal_error', message)
  }

  const { access_token, expires_in } = await answerOf<ExchangeAnswer>(response)
  if (!access_token || !expires_in) throw new EyePopError('unexpected_answer')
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
