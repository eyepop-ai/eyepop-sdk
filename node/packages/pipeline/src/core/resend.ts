import type { RetryingMessage } from '../protocol'
import { backoffDelay } from './backoff'
import type { Moment } from './moment'
import { emit, update, type Progress } from './progress'
import { findSource, patchSource, startSource } from './runs'
import { currentAttempt, seriesStart } from './series'
import { armTimer } from './timers'
import { removeUploads } from './uploads'
import { isWaiting } from './waitingList'

type RetryCause = Pick<RetryingMessage, 'reason' | 'errorCode' | 'message'>

export function scheduleResend(progress: Progress, id: string, cause: RetryCause, moment: Moment): Progress {
  const { state } = progress
  const attempt = currentAttempt(state, moment)
  const counted = update(progress, {
    series: {
      ...state.series,
      attempt: attempt + 1,
      reconnectingSince: seriesStart(state, moment),
      healthySince: undefined,
    },
  })
  const delay = backoffDelay(attempt, moment.random, state.settings)
  // The wire type of the delay is a whole number of milliseconds.
  const message = { type: 'retrying', ...cause, attempt: attempt + 1, delay: Math.trunc(delay), raw: {} } as const
  const told = emit(counted, { kind: 'deliver', runId: id, message })
  const armed = armTimer(told, delay, {
    kind: 'resend',
    sourceId: id,
  })
  return removeUploads(patchSource(armed, id, { send: 'awaitingResend' }), id)
}

export function resend(progress: Progress, id: string, { elapsed }: Moment): Progress {
  const { state } = progress
  const source = findSource(state, id)
  if (source?.send !== 'awaitingResend') return progress
  const healthy = update(progress, { series: { ...state.series, healthySince: elapsed } })
  // A waiting source goes as the probe, which has its own gate: marked, the head would wait for its own answer.
  return startSource(healthy, source, isWaiting(state.waiting, id) ? 'sent' : 'sentAgain')
}
