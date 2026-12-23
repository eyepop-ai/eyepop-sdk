/** Every failure the SDK reports. `code` is for programs, `message` is for people. */
export class EyePopError extends Error {
  override name = 'EyePopError'

  constructor(
    readonly code: string,
    message: string,
    options?: ErrorOptions,
  ) {
    super(message, options)
  }
}
