import { backoffDelay } from './backoff'
import type { Moment } from './moment'
import { update, type Progress } from './progress'
import { findSource, patchSource, startSource } from './runs'
import { currentAttempt, seriesStart } from './series'
import { armTimer } from './timers'
import { removeUploads } from './uploads'
import { isWaiting } from './waitingList'

export function scheduleResend(progress: Progress, id: string, moment: Moment): Progress {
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
  const armed = armTimer(counted, backoffDelay(attempt, moment.random, state.settings), {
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
