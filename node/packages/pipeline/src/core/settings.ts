import type { ResolvedConfig } from './config'

const SECOND = 1_000
const MINUTE = 60 * SECOND

/** Every duration in the core is in milliseconds. */
export interface Settings {
  readonly initialDelay: number
  readonly capDelay: number
  /** How long a socket stays open before the failure series that led to it is over. */
  readonly healthyDuration: number
  readonly giveUpDuration: number
  readonly waitingLimit: number
  /** How long a finite source waits for room without progress. */
  readonly waitBound: number
  /** A token with less time left than this is exchanged before a connect. */
  readonly tokenMargin: number
  /** Silence before the socket counts as dead. */
  readonly liveness: number
}

export const defaultSettings: Settings = {
  initialDelay: SECOND,
  capDelay: 60 * SECOND,
  healthyDuration: 30 * SECOND,
  giveUpDuration: 15 * MINUTE,
  waitingLimit: 256,
  waitBound: 15 * MINUTE,
  tokenMargin: 60 * SECOND,
  liveness: 60 * SECOND,
}

/** The one limit is both values: time spent reconnecting counts towards the wait bound. */
export function settingsFor({ giveUpAfterMs }: ResolvedConfig): Settings {
  return { ...defaultSettings, giveUpDuration: giveUpAfterMs, waitBound: giveUpAfterMs }
}
