import type { SetPop } from '../protocol'
import { reconnectDelay, type Pace } from './backoff'
import { tokenFor } from './credential'
import { countReconnect, recordError } from './diagnostics'
import type { Moment } from './moment'
import type { IdleReason, SocketCondition } from './output'
import { failCommand, failPending, isSetPop } from './pending'
import { emit, send, takeId, update, type Progress } from './progress'
import { closeRun, endRun, endStopped, isStopping, startSource } from './runs'
import { toCause, type SdkError } from './sdkError'
import { currentAttempt, newSeries, seriesStart } from './series'
import { isLive } from './source'
import type { Phase } from './state'
import { classify, type Failure, type Verdict } from './supervision'
import { armTimer, cancelAllTimers } from './timers'
import { unreachable } from './unreachable'
import { expireWaiting, trySendHead } from './waiting'
import { emptyWaitingList, isWaiting, reopened } from './waitingList'

export const pipelineClosed: SdkError = { kind: 'closed', message: 'the pipeline was closed' }

export function connect(progress: Progress, moment: Moment): Progress {
  return openSocket(update(progress, { series: { ...newSeries, reconnectingSince: moment.elapsed } }), moment)
}

export function openSocket(progress: Progress, moment: Moment): Progress {
  const { credential, settings } = progress.state
  const epoch = progress.state.epoch + 1
  const asked = emit(progress, { kind: 'connect', epoch, token: tokenFor(credential, moment, settings) })
  return update(asked, { phase: 'connecting', epoch })
}

/** Sends the pop that last applied, then the commands that never got an answer, then the sources. */
export function socketOpened(progress: Progress, moment: Moment): Progress {
  const { state } = progress
  const accepted = update(emit(progress, { kind: 'accept', epoch: state.epoch }), {
    phase: 'open',
    listening: { kind: 'notReading' },
    series: { ...state.series, healthySince: moment.elapsed, upgradeRetried: false },
    uploads: [],
    pending: state.pending.filter(({ issuedBy }) => issuedBy === 'caller'),
    waiting: reopened(state.waiting),
  })
  const restored = restorePop(accepted)
  const commanded = restored.state.pending.reduce((acc, { command }) => send(acc, command), restored)
  // The wait bound counts the time spent reconnecting, like the give-up limit.
  const resent = trySendHead(expireWaiting(resendSources(commanded), moment))
  const told = resent.state.series.reconnecting ? tellReconnected(resent) : resent
  return update(told, { series: { ...told.state.series, reconnecting: false } })
}

function restorePop(progress: Progress): Progress {
  const { pop } = progress.state
  if (pop === undefined) return progress
  const { id, progress: numbered } = takeId(progress)
  const command: SetPop = { type: 'setPop', id, pop, raw: {} }
  return update(numbered, { pending: [{ command, issuedBy: 'reconnect' }, ...numbered.state.pending] })
}

function resendSources(progress: Progress): Progress {
  return progress.state.sources.reduce((acc, source) => {
    if (isStopping(source)) return endStopped(acc, source)
    return isWaiting(acc.state.waiting, source.id) ? acc : startSource(acc, source, 'sentAgain')
  }, progress)
}

function tellReconnected(progress: Progress): Progress {
  return progress.state.sources.reduce(
    (acc, { id }) => emit(acc, { kind: 'deliver', runId: id, message: { type: 'reconnected', raw: {} } }),
    progress,
  )
}

export function connectionFailed(progress: Progress, failure: Failure, moment: Moment): Progress {
  const { pending, series, sources } = progress.state
  const verdict = classify(failure, {
    popPending: pending.some(isSetPop),
    upgradeRetried: series.upgradeRetried,
    hasWork: sources.length > 0 || pending.length > 0,
  })
  switch (verdict.kind) {
    case 'idle':
      return goIdle(progress, 'idle', { kind: 'serverClosedIdle' }, 'failed')
    case 'terminal':
      return giveUp(progress, verdict.cause, 'failed')
    case 'popStopped':
      return popStopped(progress, verdict.cause, moment)
    case 'retry':
      return reconnect(progress, verdict.cause, moment, 'backoff', verdict.floor)
    case 'retryWithNewToken':
      return reconnectWithNewToken(progress, verdict, moment)
    default:
      return unreachable(verdict)
  }
}

function popStopped(progress: Progress, cause: SdkError, moment: Moment): Progress {
  const setPop = progress.state.pending.find(isSetPop)
  if (setPop?.issuedBy === 'reconnect') return forgetPop(progress, cause, 'failed')
  const failed = setPop === undefined ? progress : failCommand(progress, setPop, cause)
  return reconnect(failed, cause, moment, 'backoff')
}

/** The setPop a reconnect sent failed, and sending that pop again would fail the same way. */
export function forgetPop(progress: Progress, cause: SdkError, socket: SocketCondition): Progress {
  return giveUp(update(progress, { pop: undefined, popError: cause }), cause, socket)
}

export function closePipeline(progress: Progress): Progress {
  const quitting = progress.state.phase === 'open' ? sendQuit(progress) : progress
  const ended = quitting.state.sources.reduce((acc, source) => closeRun(acc, source), quitting)
  return goIdle(failPending(ended, pipelineClosed), 'closed', { kind: 'closedByCaller' }, 'usable')
}

function sendQuit(progress: Progress): Progress {
  const { id, progress: numbered } = takeId(progress)
  return send(numbered, { type: 'quit', id, raw: {} })
}

function giveUp(progress: Progress, cause: SdkError, socket: SocketCondition): Progress {
  const ended = progress.state.sources.reduce((acc, source) => endRun(acc, source, cause), progress)
  return goIdle(recordError(failPending(ended, cause), cause), 'idle', { kind: 'gaveUp', cause }, socket)
}

function goIdle(
  progress: Progress,
  phase: Extract<Phase, 'idle' | 'closed'>,
  reason: IdleReason,
  socket: SocketCondition,
): Progress {
  return update(emit(cancelAllTimers(progress), { kind: 'goIdle', reason, socket }), {
    phase,
    sources: [],
    waiting: emptyWaitingList,
    pending: [],
    uploads: [],
  })
}

function reconnectWithNewToken(
  progress: Progress,
  { cause, after }: Extract<Verdict, { kind: 'retryWithNewToken' }>,
  moment: Moment,
): Progress {
  const { series } = progress.state
  const owing = update(progress, {
    credential: { kind: 'exchangeOwed' },
    series: { ...series, upgradeRetried: series.upgradeRetried || after === 'upgradeRefusal' },
  })
  return reconnect(owing, cause, moment, 'firstAtOnce')
}

function reconnect(progress: Progress, cause: SdkError, moment: Moment, pace: Pace, floor?: number): Progress {
  const { state } = progress
  const { settings, series, waiting } = state
  const since = state.phase === 'open' ? seriesStart(state, moment) : (series.reconnectingSince ?? moment.elapsed)
  const attempt = currentAttempt(state, moment)
  const delay = reconnectDelay(attempt, moment.random, floor, pace, settings)
  const failed = update(progress, {
    phase: 'connecting',
    series: { ...series, attempt: attempt + 1, reconnectingSince: since, reconnecting: true },
    uploads: [],
    waiting: { ...waiting, probe: undefined },
    // Its timer goes with the socket, so a source that waited for its resend waits for the next socket like any other.
    sources: state.sources.map((source) =>
      source.send === 'awaitingResend' ? { ...source, send: 'sent' as const } : source,
    ),
  })

  const isPastLimit = moment.elapsed - since >= settings.giveUpDuration
  if (isPastLimit && !state.sources.some(({ source }) => isLive(source))) return giveUp(failed, cause, 'failed')

  const closed = emit(cancelAllTimers(countReconnect(failed, cause)), { kind: 'closeSocket' })
  const told = tellReconnecting(isPastLimit ? endFiniteRuns(closed, cause) : closed, cause, attempt + 1, delay)
  return delay > 0
    ? armTimer(update(told, { phase: 'backingOff' }), delay, { kind: 'backoff' })
    : openSocket(told, moment)
}

function endFiniteRuns(progress: Progress, cause: SdkError): Progress {
  const { sources, waiting } = progress.state
  const live = sources.filter(({ source }) => isLive(source))
  const ended = sources
    .filter(({ source }) => !isLive(source))
    .reduce((acc, source) => endRun(acc, source, cause), progress)
  return update(ended, {
    sources: live,
    waiting: { ...waiting, waiters: waiting.waiters.filter((waiter) => live.some(({ id }) => id === waiter.id)) },
  })
}

function tellReconnecting(progress: Progress, cause: SdkError, attempt: number, delay: number): Progress {
  const message = {
    type: 'reconnecting',
    cause: toCause(cause),
    attempt,
    // The wire type is a whole number of milliseconds.
    delay: Math.trunc(delay),
    raw: {},
  } as const
  return progress.state.sources.reduce((acc, { id }) => emit(acc, { kind: 'deliver', runId: id, message }), progress)
}
