export interface Config {
  apiKey?: string
  accountUuid?: string
  jwt?: string
}

export type EnvironmentVariables = Record<string, string | undefined>

export function resolveConfig(config: Config, env: EnvironmentVariables) {
  const pipelineUrl = env.EYEPOP_URL ?? 'https://pipeline.eyepop.ai'
  return {
    credential: config.jwt ?? config.apiKey ?? env.EYEPOP_API_KEY,
    accountUuid: config.accountUuid ?? env.EYEPOP_ACCOUNT_UUID,
    pipelineUrl,
    exchangeUrl: pipelineUrl.replace('//pipeline.', '//compute.'),
  }
}

export type ResolvedConfig = ReturnType<typeof resolveConfig>
