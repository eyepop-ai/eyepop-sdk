import type { SdkError } from './sdkError'
import { unreachable } from './unreachable'

/** What the shell observed go wrong. A status or close code is absent when the connection failed before one arrived. */
export type Failure =
  | { readonly kind: 'exchange'; readonly status?: number; readonly retryAfter?: number }
  | { readonly kind: 'upgrade'; readonly status?: number; readonly retryAfter?: number }
  | SocketClosed
  | { readonly kind: 'unexpected' }
  | { readonly kind: 'silent' }

interface SocketClosed {
  readonly kind: 'closed'
  readonly code?: number
  readonly reason?: string
}

export interface Facts {
  readonly popPending: boolean
  readonly upgradeRetried: boolean
  readonly hasWork: boolean
}

export type Verdict =
  | { readonly kind: 'retry'; readonly cause: SdkError; readonly floor?: number }
  /** An upgrade refusal gets one such retry; an expired credential gets one each time. */
  | { readonly kind: 'retryWithNewToken'; readonly cause: SdkError; readonly after: 'upgradeRefusal' | 'expiry' }
  | { readonly kind: 'terminal'; readonly cause: SdkError }
  | { readonly kind: 'popStopped'; readonly cause: SdkError }
  | { readonly kind: 'idle' }

/** The server does not mark an error as retryable, so this decides. */
export function classify(failure: Failure, facts: Facts): Verdict {
  switch (failure.kind) {
    case 'exchange':
      return classifyExchange(failure.status, failure.retryAfter)
    case 'upgrade':
      return classifyUpgrade(failure.status, failure.retryAfter, facts)
    case 'closed':
      return classifyClose(failure, facts)
    case 'unexpected':
      return { kind: 'retry', cause: connectionFailed('the transport failed unexpectedly') }
    case 'silent':
      return { kind: 'retry', cause: connectionFailed('the socket went silent') }
    default:
      return unreachable(failure)
  }
}

function classifyExchange(status: number | undefined, retryAfter: number | undefined): Verdict {
  if (status === undefined) return { kind: 'retry', cause: connectionFailed('the token exchange could not connect') }
  const cause: SdkError = { kind: 'exchange_failed', message: 'the token exchange was refused', status }
  return isRetryable(status) ? { kind: 'retry', cause, floor: retryAfter } : { kind: 'terminal', cause }
}

function classifyUpgrade(status: number | undefined, retryAfter: number | undefined, facts: Facts): Verdict {
  if (status === undefined) return { kind: 'retry', cause: connectionFailed('the socket could not connect') }
  const cause: SdkError = { kind: 'upgrade_refused', message: 'the socket upgrade was refused', status }
  if (isRetryable(status)) return { kind: 'retry', cause, floor: retryAfter }
  const isAuthRefusal = status === 401 || status === 403
  return isAuthRefusal && !facts.upgradeRetried
    ? { kind: 'retryWithNewToken', cause, after: 'upgradeRefusal' }
    : { kind: 'terminal', cause }
}

function classifyClose({ code, reason }: SocketClosed, facts: Facts): Verdict {
  if (code === undefined) return { kind: 'retry', cause: connectionFailed('the socket dropped') }
  const cause: SdkError = { kind: 'closed', message: 'the socket closed', closeCode: code, errorCode: reason }
  if (code === 1011 && reason === 'pipeline_stopped' && facts.popPending) return { kind: 'popStopped', cause }
  if (code === 1008 && reason === 'credential_expired') return { kind: 'retryWithNewToken', cause, after: 'expiry' }
  // The SDK broke the upload protocol, so sending the upload again would break it again.
  if (code === 1008 && (reason === 'unexpected_bytes' || reason === 'credit_exceeded'))
    return { kind: 'terminal', cause }
  if (code === 1009) return { kind: 'terminal', cause }
  if (code === 1000 && reason === 'idle' && !facts.hasWork) return { kind: 'idle' }
  return { kind: 'retry', cause }
}

function isRetryable(status: number): boolean {
  return status === 429 || status >= 500
}

function connectionFailed(message: string): SdkError {
  return { kind: 'connection_failed', message }
}
