export class EyePopError extends Error {
  override name = 'EyePopError'
  readonly code: string

  constructor(code: string, message: string, options?: ErrorOptions) {
    super(message, options)
    this.code = code
  }
}

export function refusal(status: number, code = `http_${status}`, message = code): EyePopError {
  return new EyePopError(code, message)
}
