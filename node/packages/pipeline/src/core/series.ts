import type { Moment } from './moment'
import type { State } from './state'

/** The failures in a row that the backoff and the give-up limit count. Only healthy time ends it, not an open socket. */
export interface ReconnectSeries {
  readonly attempt: number
  readonly reconnectingSince?: number
  /** Absent while a source waits out the delay before it is sent again. */
  readonly healthySince?: number
  /** Whether the Runs were told of a reconnect that has not finished. */
  readonly reconnecting: boolean
  readonly upgradeRetried: boolean
}

export const newSeries: ReconnectSeries = { attempt: 0, reconnecting: false, upgradeRetried: false }

export function currentAttempt({ phase, series, settings }: State, { elapsed }: Moment): number {
  const isHealthy =
    phase === 'open' && series.healthySince !== undefined && elapsed - series.healthySince >= settings.healthyDuration
  return isHealthy ? 0 : series.attempt
}

export function seriesStart(state: State, moment: Moment): number {
  return currentAttempt(state, moment) === 0 ? moment.elapsed : (state.series.reconnectingSince ?? moment.elapsed)
}
