export const productionPipelineUrl = 'https://pipeline.eyepop.ai'

export const authUrls = {
  production: 'https://compute.eyepop.ai',
  staging: 'https://compute.staging.eyepop.xyz',
}

export const paths = {
  exchange: '/v1/auth/authenticate',
  pipeline: '/api/v1/pipeline',
}

export const accountClaim = 'https://ident.eyepop.ai/account-uuid'

export const renewTokenEarlyMs = 60_000

export const heartbeatMs = 20_000

// Each wait before trying again is random, up to a limit that doubles from the first to the longest.
export const firstWaitUpToMs = 1000
export const longestWaitMs = 30_000

// The server gives a pipeline 120 seconds to start and a photo 30 seconds to finish.
export const requestTimeoutMs = 180_000

// A new node can take 10 minutes to come up.
export const defaultTimeoutMs = 900_000
