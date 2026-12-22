import type { Cause } from '../protocol'

export type ErrorKind =
  'invalid_config' | 'exchange_failed' | 'connection_failed' | 'upgrade_refused' | 'command_rejected' | 'closed'

/** The SDK's own failure as plain data. The message never holds the API key or a token. */
export interface SdkError {
  readonly kind: ErrorKind
  readonly message: string
  readonly status?: number
  readonly closeCode?: number
  readonly errorCode?: string
}

export function toCause({ kind, status, closeCode, errorCode }: SdkError): Cause {
  return { kind, status, closeCode, errorCode, raw: {} }
}
