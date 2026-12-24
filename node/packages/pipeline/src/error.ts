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

// Only for the codes the SDK gives itself. Every other message is the server's.
const messages: Partial<Record<ErrorCode, string>> = {
  missing_api_key: 'Set EYEPOP_API_KEY, or pass an apiKey or a jwt.',
  unauthorized: 'EyePop does not accept this API key or JWT.',
  connection_failed: 'Could not reach EyePop. Check the network connection.',
  timed_out: 'EyePop took too long to answer. Try again.',
  unexpected_answer: 'EyePop sent an answer that the SDK does not understand.',
  stopped: 'The run was stopped.',
  pipeline_closed: 'This pipeline is closed. Connect a new one.',
  source_failed: 'EyePop could not process the source.',
}

/** A failure at EyePop or on the network. */
export class EyePopError extends Error {
  override readonly name = 'EyePopError'
  /** For programs, such as `'unauthorized'`. */
  readonly code: ErrorCode | (string & {})

  /** @param cause What the server or `fetch` said. */
  constructor(code: ErrorCode | (string & {}), cause?: unknown) {
    const serverMessage = typeof cause === 'string' ? cause : undefined
    super(serverMessage || messages[code as ErrorCode] || `EyePop answered with ${code}.`, { cause })
    this.code = code
  }
}
