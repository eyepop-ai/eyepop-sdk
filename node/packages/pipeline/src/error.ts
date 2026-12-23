export class EyePopError extends Error {
  override name = 'EyePopError'
  readonly code: string

  constructor(code: string, message: string) {
    super(message)
    this.code = code
  }
}

export function refusal(status: number, code = `http_${status}`, message = code): EyePopError {
  return new EyePopError(code, message)
}
