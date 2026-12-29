import { authUrls, defaultTimeoutMs, productionPipelineUrl, requestTimeoutMs } from './constants.ts'
import { EyePopError } from './error.ts'
import type { Config } from './types.ts'

export type Timers = Pick<typeof globalThis, 'setTimeout' | 'clearTimeout' | 'setInterval' | 'clearInterval'>

export interface Dependencies {
  fetch: typeof fetch
  WebSocket: typeof WebSocket
  env: Record<string, string | undefined>
  now: () => number
  random: () => number
  timers: Timers
  readFile?: (path: string) => Promise<Uint8Array>
}

export interface Settings {
  credential: string
  accountUuid: string | undefined
  pipelineUrl: string
  authUrl: string
  timeoutMs: number
  requestTimeoutMs: number
}

export type Context = Settings & Pick<Dependencies, 'fetch' | 'WebSocket' | 'now' | 'random' | 'timers' | 'readFile'>

export function createContext(config: Config, dependencies: Dependencies): Context {
  const { fetch, WebSocket, env, now, random, timers, readFile } = dependencies
  const pipelineUrl = config.pipelineUrl || env.EYEPOP_URL || productionPipelineUrl
  requireWebAddress('pipelineUrl', pipelineUrl)
  const authUrl = config.authUrl || env.EYEPOP_AUTH_URL || authUrls[environmentOf(pipelineUrl)]
  requireWebAddress('authUrl', authUrl)
  const timeoutMs = config.timeoutMs ?? defaultTimeoutMs
  return {
    fetch,
    WebSocket,
    now,
    random,
    timers,
    ...(readFile && { readFile }),
    credential: firstSet(config.jwt, config.apiKey, env.EYEPOP_JWT, env.EYEPOP_API_KEY),
    accountUuid: config.accountUuid ?? env.EYEPOP_ACCOUNT_UUID,
    pipelineUrl,
    authUrl,
    timeoutMs,
    requestTimeoutMs: Math.min(requestTimeoutMs, timeoutMs),
  }
}

function firstSet(...credentials: (string | undefined)[]): string {
  const credential = credentials.map((value) => value?.trim()).find(Boolean)
  if (!credential) throw new EyePopError('missing_api_key')
  return credential
}

function requireWebAddress(setting: 'pipelineUrl' | 'authUrl', address: string): void {
  const protocol = URL.parse(address)?.protocol
  if (protocol !== 'http:' && protocol !== 'https:')
    throw new EyePopError('invalid_request', `${setting} must be an http or https address.`)
}

function environmentOf(pipelineUrl: string): keyof typeof authUrls {
  return new URL(pipelineUrl).hostname.endsWith('.eyepop.xyz') ? 'staging' : 'production'
}
