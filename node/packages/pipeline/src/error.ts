const messages: Record<string, string> = {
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

export class EyePopError extends Error {
  override name = 'EyePopError'
  readonly code: string

  constructor(code: string, cause?: unknown) {
    const serverMessage = typeof cause === 'string' ? cause : undefined
    super(messages[code] ?? (serverMessage || `EyePop answered with ${code}.`), { cause })
    this.code = code
  }
}
