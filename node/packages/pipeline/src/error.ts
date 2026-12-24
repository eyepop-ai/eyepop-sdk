/** The codes a program can act on. The server may add others, so `EyePopError.code` takes any string too. */
export type ErrorCode =
  | 'missing_api_key'
  | 'unauthorized'
  | 'forbidden'
  | 'account_required'
  | 'rate_limited'
  | 'connection_failed'
  | 'timed_out'
  | 'unexpected_answer'
  | 'stopped'
  | 'pipeline_closed'
  | 'invalid_request'
  | 'invalid_pop'
  | 'unsupported_pop'
  | 'ability_unavailable'
  | 'origin_not_allowed'
  | 'too_large'
  | 'unsupported_media_type'
  | 'not_a_single_image'
  | 'source_failed'
  | 'source_timeout'
  | 'live_source_open'
  | 'queue_full'
  | 'overloaded'
  | 'shutting_down'
  | 'pipeline_start_failed'
  | 'pipeline_stopped'
  | 'internal_error'

const messages: Partial<Record<ErrorCode, string>> = {
  missing_api_key: 'Set EYEPOP_API_KEY, or pass an apiKey or a jwt.',
  unauthorized: 'EyePop did not accept the API key or JWT.',
  forbidden: 'This API key or JWT has no access to the account.',
  account_required: 'This API key or JWT can use several accounts. Set EYEPOP_ACCOUNT_UUID, or pass an accountUuid.',
  rate_limited: 'Too many requests. Try again in a moment.',
  connection_failed: 'Could not reach EyePop. Check the network connection.',
  timed_out: 'EyePop took too long to answer. Try again.',
  unexpected_answer: 'EyePop sent an answer that the SDK does not understand.',
  too_large: 'The photo is too large.',
  source_failed: 'EyePop could not process the source.',
  source_timeout: 'The photo took too long. Try again.',
  not_a_single_image: 'The file is not a single photo.',
  live_source_open: 'This pipeline already plays a livestream. Stop it first, or connect another pipeline.',
  stopped: 'The run was stopped.',
  pipeline_closed: 'This pipeline is closed. Connect a new one.',
  overloaded: 'EyePop is busy. Try again in a moment.',
  pipeline_start_failed: 'EyePop is busy. Try again in a moment.',
  pipeline_stopped: 'Something went wrong at EyePop. Try again.',
  internal_error: 'Something went wrong at EyePop. Try again.',
}

/** A failure at EyePop or on the network. */
export class EyePopError extends Error {
  override readonly name = 'EyePopError'
  /** For programs, such as `'unauthorized'`. */
  readonly code: ErrorCode | (string & {})
  /** How long EyePop asked to wait before trying again, or 0. */
  readonly retryAfterMs: number

  /** @param cause What the server or `fetch` said. */
  constructor(code: ErrorCode | (string & {}), cause?: unknown, retryAfterMs = 0) {
    const serverMessage = typeof cause === 'string' ? cause : undefined
    super(messages[code as ErrorCode] ?? (serverMessage || `EyePop answered with ${code}.`), { cause })
    this.code = code
    this.retryAfterMs = retryAfterMs
  }
}
