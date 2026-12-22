import { connectionFailed } from './connection'
import type { Moment } from './moment'
import { send, update, type Progress } from './progress'
import { armTimer, isArmed } from './timers'

/** Only time spent waiting for a frame counts as silence. */
export type Listening =
  { readonly kind: 'notReading' } | { readonly kind: 'reading'; readonly since: number; readonly ping: 'due' | 'sent' }

const LIVENESS_PING_ID = 'liveness'

// One timer covers a quiet socket and looks again when it runs out, so a frame costs no timer.
export function startReading(progress: Progress, { elapsed }: Moment): Progress {
  const { listening, timers, settings } = progress.state
  if (listening.kind === 'reading') return progress
  const reading = update(progress, { listening: { kind: 'reading', since: elapsed, ping: 'due' } })
  return isArmed(timers, 'liveness') ? reading : armTimer(reading, settings.liveness / 2, { kind: 'liveness' })
}

export function frameHeard(progress: Progress): Progress {
  return progress.state.listening.kind === 'notReading'
    ? progress
    : update(progress, { listening: { kind: 'notReading' } })
}

export function checkLiveness(progress: Progress, moment: Moment): Progress {
  const { listening, settings } = progress.state
  if (listening.kind === 'notReading') return progress
  const quiet = moment.elapsed - listening.since
  if (quiet >= settings.liveness) return connectionFailed(progress, { kind: 'silent' }, moment)
  const half = settings.liveness / 2
  if (listening.ping === 'due' && quiet < half) return armTimer(progress, half - quiet, { kind: 'liveness' })
  const pinged = listening.ping === 'due' ? sendPing(progress, listening.since) : progress
  return armTimer(pinged, settings.liveness - quiet, { kind: 'liveness' })
}

function sendPing(progress: Progress, since: number): Progress {
  const pinged = send(progress, { type: 'ping', id: LIVENESS_PING_ID, raw: {} })
  return update(pinged, { listening: { kind: 'reading', since, ping: 'sent' } })
}
