export class EyePopError extends Error {
  override name = 'EyePopError'
  readonly code: string

  constructor(code: string, message: string) {
    super(message)
    this.code = code
  }
}

export async function errorFrom(response: Response): Promise<EyePopError> {
  const { error, message } = await response.json().catch(() => ({}))
  const details = typeof error === 'object' ? error : { code: error, message }
  const code = details.code ?? `http_${response.status}`
  return new EyePopError(code, details.message ?? code)
}
