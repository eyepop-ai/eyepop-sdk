export const productionPipelineUrl = 'https://pipeline.eyepop.ai'

export const authUrls = {
  production: 'https://compute.eyepop.ai',
  staging: 'https://compute.staging.eyepop.xyz',
}

export const paths = {
  exchange: '/v1/auth/authenticate',
  pipeline: '/api/v1/pipeline',
  media: '/api/v1/media',
}

export const accountClaim = 'https://ident.eyepop.ai/account-uuid'

export const renewTokenEarlyMs = 60_000

export const heartbeatMs = 20_000

export const firstWaitUpToMs = 1000
export const longestWaitMs = 30_000

export const requestTimeoutMs = 180_000

export const defaultTimeoutMs = 900_000

export const notYetRecordedTimeoutMs = 30_000
