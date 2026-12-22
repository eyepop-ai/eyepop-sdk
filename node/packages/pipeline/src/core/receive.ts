import type { EndMessage, ErrorMessage, Message, Pong, Result, RunMessage } from '../protocol'
import { commandAnswered, commandRefused, toRejection } from './commands'
import { recordError } from './diagnostics'
import type { Moment } from './moment'
import { findPending } from './pending'
import { emit, type Progress } from './progress'
import { scheduleResend } from './resend'
import { closeRun, endStopped, findSentSource, isStopping, removeSource, type OpenSource } from './runs'
import { seriesStart } from './series'
import { isLive, preempts } from './source'
import { unreachable } from './unreachable'
import { addCredit } from './uploads'
import { sourceRefused, sourceTaken } from './waiting'
import { isHeldBack } from './waitingList'

export function receive(progress: Progress, message: Message, moment: Moment): Progress {
  switch (message.type) {
    case 'result':
    case 'pong':
      return answered(progress, message, moment)
    case 'send':
      return addCredit(progress, message.id, message.member, message.credit)
    case 'credit':
      return addCredit(progress, message.id, message.member, message.bytes)
    case 'start':
    case 'prediction':
    case 'dropped':
    case 'usage':
      return deliver(progress, message, moment)
    case 'end':
      return sourceEnded(progress, message, moment)
    case 'error':
      return refused(progress, message, moment)
    case 'done':
    case undefined:
      return progress
    default:
      return unreachable(message)
  }
}

function answered(progress: Progress, answer: Result | Pong, moment: Moment): Progress {
  const pending = findPending(progress.state, answer.id)
  return pending === undefined ? sourceTaken(progress, answer.id, moment) : commandAnswered(progress, pending, answer)
}

function deliver(progress: Progress, message: Extract<RunMessage, { id: string }>, moment: Moment): Progress {
  const { id } = message
  if (findSentSource(progress.state, id) === undefined) return progress
  return sourceTaken(emit(progress, { kind: 'deliver', runId: id, message }), id, moment)
}

function sourceEnded(progress: Progress, end: EndMessage, moment: Moment): Progress {
  const source = findSentSource(progress.state, end.id)
  // The server does not hold a source that the waiting list holds back, so an end for it ends nothing.
  if (source === undefined || isHeldBack(progress.state.waiting, end.id)) return progress
  if (isStopping(source)) return endStopped(progress, source)
  // A live source that ends this way is a stream that stopped, not a result: it starts again.
  if (isLive(source.source) && (end.reason === 'eos' || end.reason === 'error')) {
    return scheduleResend(
      progress,
      end.id,
      { reason: end.reason, ...(end.message === undefined ? {} : { message: end.message }) },
      moment,
    )
  }
  return removeSource(closeRun(emit(progress, { kind: 'deliver', runId: end.id, message: end }), source), end.id)
}

function refused(progress: Progress, message: ErrorMessage, moment: Moment): Progress {
  const error = toRejection(message)
  if (message.id === undefined) return recordError(progress, error)
  const failed = commandRefused(progress, message.id, error)
  if (failed !== undefined) return failed
  const source = findSentSource(progress.state, message.id)
  return source === undefined ? recordError(progress, error) : refuseSource(progress, source, message, moment)
}

function refuseSource(progress: Progress, source: OpenSource, refusal: ErrorMessage, moment: Moment): Progress {
  if (isStopping(source)) return endStopped(progress, source)
  if (refusal.error === 'queue_full' && !preempts(source.source)) return sourceRefused(progress, source, moment)
  if (refusal.error === 'overloaded') return sourceOverloaded(progress, source, refusal, moment)
  return removeSource(closeRun(progress, source, toRejection(refusal)), source.id)
}

function sourceOverloaded(progress: Progress, source: OpenSource, refusal: ErrorMessage, moment: Moment): Progress {
  const { state } = progress
  // A waiting source is on the wire only as the probe, so this answers no send, and a resend would send it twice.
  if (isHeldBack(state.waiting, source.id)) return progress
  const isPastLimit = moment.elapsed - seriesStart(state, moment) >= state.settings.giveUpDuration
  return isPastLimit && !isLive(source.source)
    ? removeSource(closeRun(progress, source, toRejection(refusal)), source.id)
    : scheduleResend(
        progress,
        source.id,
        { reason: 'overloaded', errorCode: refusal.error, message: refusal.message },
        moment,
      )
}
