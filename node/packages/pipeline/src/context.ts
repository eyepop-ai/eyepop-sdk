import { authUrls, productionPipelineUrl } from './constants.ts'

export interface Config {
  apiKey?: string
  accountUuid?: string
  jwt?: string
}

export interface Dependencies {
  fetch: typeof fetch
  env: Record<string, string | undefined>
}

export type Context = ReturnType<typeof createContext>

export function createContext(config: Config, { fetch, env }: Dependencies) {
  const pipelineUrl = env.EYEPOP_URL || productionPipelineUrl
  return {
    fetch,
    credential: (config.jwt ?? config.apiKey ?? env.EYEPOP_API_KEY)?.trim(),
    accountUuid: config.accountUuid ?? env.EYEPOP_ACCOUNT_UUID,
    pipelineUrl,
    authUrl: env.EYEPOP_AUTH_URL || authUrls[environmentOf(pipelineUrl)],
  }
}

export function isSameContext(one: Context, other: Context): boolean {
  return (Object.keys(one) as (keyof Context)[]).every((setting) => one[setting] === other[setting])
}

function environmentOf(pipelineUrl: string): keyof typeof authUrls {
  return new URL(pipelineUrl).hostname.endsWith('.eyepop.xyz') ? 'staging' : 'production'
}
