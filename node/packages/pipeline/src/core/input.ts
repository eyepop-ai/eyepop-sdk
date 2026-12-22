import type { GetGraphFormat, Message, Pop } from '../protocol'
import type { Source } from './source'
import type { Failure } from './supervision'

export type CallerInput =
  | { readonly kind: 'setPop'; readonly pop: Pop }
  | { readonly kind: 'getGraph'; readonly format: GetGraphFormat; readonly verbose?: boolean }
  | { readonly kind: 'ping' }
  | { readonly kind: 'setSource'; readonly source: Source }
  | { readonly kind: 'stopSource'; readonly id: string }
  | { readonly kind: 'quit' }

export interface UploadRead {
  readonly kind: 'uploadRead'
  readonly epoch: number
  readonly id: string
  readonly token: number
  readonly data: Uint8Array
  readonly last: boolean
}

export interface UploadFailed {
  readonly kind: 'uploadFailed'
  readonly epoch: number
  readonly id: string
  readonly token: number
  readonly cause: unknown
}

/** About one socket or connect attempt, stamped with the epoch of the connect that made it. The step drops a stale one. */
export type SocketInput =
  | { readonly kind: 'exchanged'; readonly epoch: number; readonly expiresAt: number }
  | { readonly kind: 'opened'; readonly epoch: number }
  /** The shell starts to wait for a frame. */
  | { readonly kind: 'reading'; readonly epoch: number }
  | { readonly kind: 'received'; readonly epoch: number; readonly message: Message }
  | { readonly kind: 'malformed'; readonly epoch: number; readonly reason: string }
  | { readonly kind: 'failed'; readonly epoch: number; readonly failure: Failure }
  | UploadRead
  | UploadFailed

export type Input = CallerInput | SocketInput | { readonly kind: 'elapsed'; readonly timerId: number }
