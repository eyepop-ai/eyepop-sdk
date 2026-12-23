export interface Config {
  apiKey?: string
  accountUuid?: string
  jwt?: string
}

export type Environment = Record<string, string | undefined>

export function settingsFrom(config: Config, env: Environment) {
  return {
    credential: config.jwt ?? config.apiKey ?? env.EYEPOP_API_KEY,
    accountUuid: config.accountUuid ?? env.EYEPOP_ACCOUNT_UUID,
    pipelineUrl: env.EYEPOP_URL ?? 'https://pipeline.eyepop.ai',
    authUrl: env.EYEPOP_AUTH_URL ?? 'https://compute.eyepop.ai',
  }
}

export type Settings = ReturnType<typeof settingsFrom>
