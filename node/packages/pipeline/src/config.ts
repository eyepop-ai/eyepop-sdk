export interface Config {
  apiKey?: string
  accountUuid?: string
  jwt?: string
}

export type EnvironmentVariables = Record<string, string | undefined>

const authUrls = {
  production: 'https://compute.eyepop.ai',
  staging: 'https://compute.staging.eyepop.xyz',
}

export function resolveConfig(config: Config, env: EnvironmentVariables) {
  const pipelineUrl = env.EYEPOP_URL ?? 'https://pipeline.eyepop.ai'
  return {
    credential: config.jwt ?? config.apiKey ?? env.EYEPOP_API_KEY,
    accountUuid: config.accountUuid ?? env.EYEPOP_ACCOUNT_UUID,
    pipelineUrl,
    authUrl: env.EYEPOP_AUTH_URL ?? authUrls[environmentOf(pipelineUrl)],
  }
}

function environmentOf(pipelineUrl: string): keyof typeof authUrls {
  return new URL(pipelineUrl).hostname.endsWith('.eyepop.xyz') ? 'staging' : 'production'
}

export type ResolvedConfig = ReturnType<typeof resolveConfig>
