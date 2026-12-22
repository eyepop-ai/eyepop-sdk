import type { Settings } from './settings'

type Delays = Pick<Settings, 'initialDelay' | 'capDelay'>

/** firstAtOnce: the first failure of a series only, so that repeated failures do not hammer the server. */
export type Pace = 'backoff' | 'firstAtOnce'

const LARGEST_DOUBLING = 30

export function backoffDelay(attempt: number, random: number, { initialDelay, capDelay }: Delays): number {
  const ceiling = Math.min(capDelay, initialDelay * 2 ** Math.min(attempt, LARGEST_DOUBLING))
  return ceiling * Math.min(Math.max(random, 0), 1)
}

/** The floor is a Retry-After, capped so that a bad header cannot stall a Pipeline. */
export function reconnectDelay(
  attempt: number,
  random: number,
  floor: number | undefined,
  pace: Pace,
  delays: Delays,
): number {
  if (pace === 'firstAtOnce' && attempt === 0) return 0
  return Math.max(Math.min(floor ?? 0, delays.capDelay), backoffDelay(attempt, random, delays))
}
