/** Everything is optional. What is left out comes from the environment. */
export interface Config {
  /** Defaults to `EYEPOP_API_KEY`. Keep it on a server, never in a web page. */
  apiKey?: string
  /** Defaults to `EYEPOP_ACCOUNT_UUID`. Needed only when the key can use several accounts. */
  accountUuid?: string
  /** The login token of a signed-in EyePop user, for a web page. Used instead of an API key. */
  jwt?: string
}

// A browser has no `process`.
const environment = globalThis.process?.env ?? {}

export const pipelineUrl = () => environment.EYEPOP_URL || 'https://pipeline.eyepop.ai'
export const authUrl = () => environment.EYEPOP_AUTH_URL || 'https://compute.eyepop.ai'
export const credentialOf = (config: Config) => config.jwt || config.apiKey || environment.EYEPOP_API_KEY
export const accountOf = (config: Config) => config.accountUuid || environment.EYEPOP_ACCOUNT_UUID
