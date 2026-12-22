import { expect, test } from 'vitest'
import { reconnectDelay } from '../../src/core/backoff'
import { defaultSettings } from '../../src/core/settings'
import { loadFixture, replay, type FixtureCase } from './fixtures'

interface BackoffCase extends FixtureCase {
  readonly attempt: number
  readonly random: number
  readonly floorMs?: number
  readonly immediate?: boolean
  readonly settings?: { readonly initialMs?: number; readonly capMs?: number }
  readonly delayMs: number
}

const cases: readonly BackoffCase[] = loadFixture('backoff.json')

replay(cases, ({ attempt, random, floorMs, immediate, settings, delayMs }) => {
  const got = reconnectDelay(attempt, random, floorMs, immediate ? 'firstAtOnce' : 'backoff', {
    initialDelay: settings?.initialMs ?? defaultSettings.initialDelay,
    capDelay: settings?.capMs ?? defaultSettings.capDelay,
  })
  return got === delayMs ? '' : `delayed ${got} ms, want ${delayMs}`
})

test('an endless series and an endless floor still give a finite delay', () => {
  expect(reconnectDelay(Infinity, 1, Infinity, 'backoff', defaultSettings)).toBe(defaultSettings.capDelay)
})
