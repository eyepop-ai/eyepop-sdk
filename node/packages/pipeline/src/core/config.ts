import type { SdkError } from './sdkError'
import { defaultSettings } from './settings'

/** Holds the key where printing, inspecting or serializing the configuration cannot show it. */
export class ApiKey {
  readonly #text: string

  constructor(text: string) {
    this.#text = text
  }

  reveal(): string {
    return this.#text
  }

  toString(): string {
    return '***'
  }

  toJSON(): string {
    return '***'
  }
}

export type Auth =
  { readonly kind: 'anonymous' } | { readonly kind: 'exchange'; readonly authUrl: string; readonly apiKey: ApiKey }

export interface ResolvedConfig {
  readonly pipelineUrl: string
  readonly auth: Auth
  /** 32 lowercase hex digits. */
  readonly accountUuid?: string
  readonly giveUpAfterMs: number
}

export interface ConfigArgs {
  readonly pipelineUrl?: string
  readonly authUrl?: string
  readonly apiKey?: string
  readonly accountUuid?: string
  /** Not read from the environment. */
  readonly giveUpAfterMs?: number
}

export type ConfigResult =
  | { readonly kind: 'resolved'; readonly config: ResolvedConfig }
  | { readonly kind: 'refused'; readonly error: SdkError }

interface EnvironmentRow {
  readonly pipelineUrl: string
  readonly authUrl?: string
}

const PRODUCTION: EnvironmentRow = { pipelineUrl: 'https://pipeline.eyepop.ai', authUrl: 'https://compute.eyepop.ai' }
const LOCAL: EnvironmentRow = { pipelineUrl: 'http://127.0.0.1:9002' }

const URL_RULE = 'must be an absolute https URL, or http to a loopback host, and hold no user info'
const ABSOLUTE_HTTP_URL = /^https?:\/\/[^/\\]/i
const CONTROL_CHARACTER = /\p{Cc}/u
const LOOPBACK_HOST = /^(localhost|127\.\d+\.\d+\.\d+|\[::1\])$/
const UUID = /^([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|[0-9a-f]{32})$/i

/** Explicit values win over the environment, and a blank value counts as unset. No refusal echoes a value. */
export function configFromEnvironment(
  env: Readonly<Record<string, string | undefined>>,
  args: ConfigArgs = {},
): ConfigResult {
  const row = environmentRow(given(env.EYEPOP_ENV))
  if (row === undefined) return refused('EYEPOP_ENV is not the name of an environment')

  const pipelineUrl = checkedUrl(given(args.pipelineUrl) ?? given(env.EYEPOP_URL) ?? row.pipelineUrl)
  if (pipelineUrl === undefined) return refused(`the pipeline URL ${URL_RULE}`)

  const auth = resolveAuth(
    given(args.authUrl) ?? given(env.EYEPOP_AUTH_URL) ?? row.authUrl,
    given(args.apiKey) ?? given(env.EYEPOP_API_KEY),
  )
  if (typeof auth === 'string') return refused(auth)

  const uuid = given(args.accountUuid) ?? given(env.EYEPOP_ACCOUNT_UUID)
  if (uuid !== undefined && !UUID.test(uuid)) return refused('the account UUID is not a UUID')

  const giveUpAfterMs = args.giveUpAfterMs ?? defaultSettings.giveUpDuration
  // Written so that NaN is refused too.
  if (!(giveUpAfterMs > 0)) return refused('the give-up limit must be more than zero')

  return {
    kind: 'resolved',
    config: { pipelineUrl, auth, accountUuid: uuid?.replaceAll('-', '').toLowerCase(), giveUpAfterMs },
  }
}

function refused(message: string): ConfigResult {
  return { kind: 'refused', error: { kind: 'invalid_config', message } }
}

function given(text: string | undefined): string | undefined {
  return text === undefined || text.trim() === '' ? undefined : text
}

function environmentRow(name: string | undefined): EnvironmentRow | undefined {
  switch (name) {
    case undefined:
    case 'production':
      return PRODUCTION
    case 'local':
      return LOCAL
    default:
      return undefined
  }
}

/** The auth, or the message that refuses it. */
function resolveAuth(authUrlText: string | undefined, apiKey: string | undefined): Auth | string {
  if (authUrlText === undefined) {
    return apiKey === undefined ? { kind: 'anonymous' } : 'an API key needs an auth URL'
  }
  const authUrl = checkedUrl(authUrlText)
  if (authUrl === undefined) return `the auth URL ${URL_RULE}`
  if (apiKey === undefined) return 'an auth URL needs an API key: set EYEPOP_API_KEY'
  return { kind: 'exchange', authUrl, apiKey: new ApiKey(apiKey) }
}

// Plain http would send the API key or the token in the clear, and a password in a URL is printed wherever the URL is.
function checkedUrl(text: string): string | undefined {
  // The URL parser drops surrounding space and control characters and guesses missing slashes; a value is used as given.
  if (text !== text.trim() || CONTROL_CHARACTER.test(text) || !ABSOLUTE_HTTP_URL.test(text)) return undefined
  if (!URL.canParse(text)) return undefined
  const url = new URL(text)
  if (url.username !== '' || url.password !== '') return undefined
  return url.protocol === 'https:' || LOOPBACK_HOST.test(url.hostname) ? url.href : undefined
}
