import type { ErrorCode } from './protocol.generated.ts'

export type { ErrorCode }

const messagesOfOwnCodes: Partial<Record<ErrorCode, string>> = {
  missing_api_key: 'Set EYEPOP_API_KEY, or pass an apiKey or a jwt.',
  unauthorized: 'EyePop does not accept this API key or JWT.',
  connection_failed: 'Could not reach EyePop. Check the network connection.',
  timed_out: 'EyePop took too long to answer. Try again.',
  unexpected_answer: 'EyePop sent an answer that the SDK does not understand.',
  stopped: 'The run was stopped.',
  pipeline_closed: 'This pipeline is closed. Connect a new one.',
  path_unsupported: 'Files cannot be read by path here. Pass a File, a Blob, the bytes or an address.',
  source_failed: 'EyePop could not process the source.',
}

/** A failure at EyePop or on the network. */
export class EyePopError extends Error {
  override readonly name = 'EyePopError'
  /** For programs, such as `'unauthorized'`. */
  readonly code: ErrorCode | (string & {})

  /**
   * @param message What went wrong, such as the server's words. Without one, the SDK's own text for the code.
   * @param cause What the server said, or the error that `fetch`, `readFile` or reading an answer threw.
   */
  constructor(code: ErrorCode | (string & {}), message?: string, cause?: unknown) {
    const givenMessage = typeof message === 'string' ? message : undefined
    const text = givenMessage || messagesOfOwnCodes[code as ErrorCode] || `EyePop answered with ${code}.`
    const options = cause === undefined ? undefined : { cause }
    super(text, options)
    this.code = code
  }
}
