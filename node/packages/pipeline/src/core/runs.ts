import type { UploadFailed } from './input'
import type { Moment } from './moment'
import type { RunOutcome } from './output'
import { emit, send, update, type Progress } from './progress'
import type { SdkError } from './sdkError'
import { toSetSource, type Source } from './source'
import type { State } from './state'
import { cancelTimer } from './timers'
import { unreachable } from './unreachable'
import { addChunkedUpload, findUpload, removeUploads, startUpload } from './uploads'
import { isHeldBack, withoutWaiter } from './waitingList'

/** Why a source is stopping. A cancel wins over a failed stream. */
export type StopCause =
  | { readonly kind: 'none' }
  | { readonly kind: 'cancelled' }
  | { readonly kind: 'streamFailed'; readonly cause: unknown }

/** sentAgain: sent again and not answered yet, so the head of the waiting list waits for the answer. */
export type SendState = 'sent' | 'sentAgain' | 'awaitingResend'

export interface OpenSource {
  readonly id: string
  readonly source: Source
  readonly send: SendState
  /** Whether the server ever answered or sent a message for it, so that it held a slot. */
  readonly accepted: boolean
  readonly stop: StopCause
}

export function newSource(id: string, source: Source): OpenSource {
  return { id, source, send: 'sent', accepted: false, stop: { kind: 'none' } }
}

export function isStopping({ stop }: OpenSource): boolean {
  return stop.kind !== 'none'
}

export function findSource({ sources }: State, id: string): OpenSource | undefined {
  return sources.find((source) => source.id === id)
}

/** A source on the wire. A message for one that waits to be sent again belongs to its earlier send. */
export function findSentSource(state: State, id: string): OpenSource | undefined {
  const source = findSource(state, id)
  return source?.send === 'awaitingResend' ? undefined : source
}

export function patchSource(progress: Progress, id: string, changes: Partial<OpenSource>): Progress {
  return update(progress, {
    sources: progress.state.sources.map((source) => (source.id === id ? { ...source, ...changes } : source)),
  })
}

export function startSource(
  progress: Progress,
  { id, source }: OpenSource,
  sendState: 'sent' | 'sentAgain' = 'sent',
): Progress {
  const started = patchSource(progress, id, { send: sendState })
  const header = toSetSource(id, source)
  const { media } = source
  switch (media.kind) {
    case 'url':
    case 'asset':
      return send(started, header)
    case 'upload':
      return startUpload(started, header, media.content)
    case 'group':
      return media.members.reduce(
        (acc, member, index) => (member.kind === 'upload' ? addChunkedUpload(acc, id, member.content, index) : acc),
        send(started, header),
      )
    default:
      return unreachable(media)
  }
}

export function cancelRun(progress: Progress, id: string, moment: Moment): Progress {
  const source = findSource(progress.state, id)
  if (source === undefined || source.stop.kind === 'cancelled') return progress
  const cancelled = patchSource(progress, id, { stop: { kind: 'cancelled' } })
  // Its stream failed and it is stopping already: the cancel only changes how its Run ends.
  return isStopping(source) ? cancelled : stopSource(cancelled, id, moment)
}

/** A failure of a read that no upload waits for (a replaced send, a cancelled source) is stale. */
export function uploadFailed(progress: Progress, { id, token, cause }: UploadFailed, moment: Moment): Progress {
  const source = findSource(progress.state, id)
  if (source === undefined || findUpload(progress, id, token) === undefined) return progress
  const stop: StopCause = source.stop.kind === 'cancelled' ? source.stop : { kind: 'streamFailed', cause }
  return stopSource(patchSource(progress, id, { stop }), id, moment)
}

function stopSource(progress: Progress, id: string, moment: Moment): Progress {
  const source = findSource(progress.state, id)
  if (source === undefined) return progress
  if (isOnServer(progress.state, source)) {
    return removeUploads(send(progress, { type: 'stopSource', id, raw: {} }), id)
  }
  return endStopped(restartHealthy(progress, source, moment), source)
}

/** The wait before a resend stopped the healthy clock, and a source that ends has no resend to start it again. */
export function restartHealthy(progress: Progress, ending: OpenSource, { elapsed }: Moment): Progress {
  return ending.send === 'awaitingResend'
    ? update(progress, { series: { ...progress.state.series, healthySince: elapsed } })
    : progress
}

function isOnServer({ phase, uploads, waiting }: State, { id, send: sendState }: OpenSource): boolean {
  const isUnread = uploads.some((upload) => upload.id === id && upload.kind === 'whole')
  return phase === 'open' && sendState !== 'awaitingResend' && !isUnread && !isHeldBack(waiting, id)
}

export function endStopped(progress: Progress, source: OpenSource): Progress {
  return removeSource(endRun(progress, source), source.id)
}

/** Closes the Run after an end message when its source was stopping. The source stays in the state. */
export function endRun(progress: Progress, source: OpenSource, error?: SdkError): Progress {
  const delivered = isStopping(source)
    ? emit(progress, {
        kind: 'deliver',
        runId: source.id,
        message: { type: 'end', id: source.id, reason: 'stopped', raw: {} },
      })
    : progress
  return closeRun(delivered, source, error)
}

/** The one place that decides how a Run ends. */
export function closeRun(progress: Progress, source: OpenSource, error?: SdkError): Progress {
  return emit(progress, { kind: 'closeRun', runId: source.id, outcome: outcomeOf(source.stop, error) })
}

function outcomeOf(stop: StopCause, error: SdkError | undefined): RunOutcome {
  switch (stop.kind) {
    case 'cancelled':
      return { kind: 'ended' }
    case 'streamFailed':
      return stop
    case 'none':
      return error === undefined ? { kind: 'ended' } : { kind: 'failed', error }
    default:
      return unreachable(stop)
  }
}

export function removeSource(progress: Progress, id: string): Progress {
  const { sources, waiting } = progress.state
  const removed = update(progress, {
    sources: sources.filter((source) => source.id !== id),
    waiting: withoutWaiter(waiting, id),
  })
  return removeUploads(settleEmptyList(cancelTimer(removed, { kind: 'resend', sourceId: id })), id)
}

function settleEmptyList(progress: Progress): Progress {
  const { waiting } = progress.state
  if (waiting.waiters.length > 0) return progress
  return cancelTimer(update(progress, { waiting: { ...waiting, attempt: 0 } }), { kind: 'waiting' })
}
