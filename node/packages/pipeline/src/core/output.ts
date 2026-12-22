import type { Pong, Result, RunMessage } from '../protocol'
import type { ConnectToken } from './credential'
import type { Frame } from './frames'
import type { SdkError } from './sdkError'
import type { UploadContent } from './source'

export type RunOutcome =
  /** The server ended the Run, or the caller cancelled it. */
  | { readonly kind: 'ended' }
  | { readonly kind: 'failed'; readonly error: SdkError }
  /** The caller's own upload stream failed, which is not an error of the SDK. */
  | { readonly kind: 'streamFailed'; readonly cause: unknown }

export type IdleReason =
  | { readonly kind: 'closedByCaller' }
  /** The server closed a socket that had nothing to do. */
  | { readonly kind: 'serverClosedIdle' }
  | { readonly kind: 'gaveUp'; readonly cause: SdkError }

/** A socket that failed or that the server closed is let go without draining it. */
export type SocketCondition = 'usable' | 'failed'

/** Up to count bytes of a chunked upload, or all count bytes of a whole one. The answer echoes the epoch and the token. */
export interface ReadUpload {
  readonly kind: 'readUpload'
  readonly epoch: number
  readonly id: string
  /** Tells a source sent again from its earlier send. */
  readonly token: number
  readonly member?: number
  readonly content: UploadContent
  readonly count: number
  readonly extent: 'whole' | 'chunk'
}

/** What the shell does, in order. */
export type Output =
  | { readonly kind: 'issued'; readonly id: string }
  | { readonly kind: 'send'; readonly frame: Frame }
  | ReadUpload
  | { readonly kind: 'deliver'; readonly runId: string; readonly message: RunMessage }
  | { readonly kind: 'closeRun'; readonly runId: string; readonly outcome: RunOutcome }
  | { readonly kind: 'completed'; readonly commandId: string; readonly answer: Result | Pong }
  | { readonly kind: 'commandFailed'; readonly commandId: string; readonly error: SdkError }
  | { readonly kind: 'connect'; readonly epoch: number; readonly token: ConnectToken }
  /** Keep the socket that opened. Without this the shell closes it. */
  | { readonly kind: 'accept'; readonly epoch: number }
  | { readonly kind: 'closeSocket' }
  /** Let go of the socket or the connect in flight, after flushing a quit frame, and stay without one. */
  | { readonly kind: 'goIdle'; readonly reason: IdleReason; readonly socket: SocketCondition }
  | { readonly kind: 'startTimer'; readonly id: number; readonly delay: number }
  | { readonly kind: 'cancelTimer'; readonly id: number }
