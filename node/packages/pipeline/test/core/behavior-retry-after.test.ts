import { expect, test } from 'vitest'
import { parseRetryAfter } from '../../src/core/retryAfter'
import { loadFixture, replay, type FixtureCase } from './fixtures'

interface RetryAfterCase extends FixtureCase {
  readonly value: string | null
  readonly now: string
  readonly delayMs: number | null
}

const cases: readonly RetryAfterCase[] = loadFixture('retryAfter.json')

replay(cases, ({ value, now, delayMs }) => {
  const got = parseRetryAfter(value, Date.parse(now)) ?? null
  return got === delayMs ? '' : `parsed to ${got} ms, want ${delayMs}`
})

test.each(['9'.repeat(17), '9'.repeat(400)])('a number of seconds too large to hold stays finite', (value) => {
  expect(parseRetryAfter(value, 0)).toBe(Number.MAX_SAFE_INTEGER)
})

test.each(['Invalid Date', 'Tue, 31 Feb 2026 00:00:00 GMT', 'Thu, 01 Jan 2026 24:00:00 GMT'])(
  'a date that does not exist is no hint: %s',
  (value) => {
    expect(parseRetryAfter(value, 0)).toBeUndefined()
  },
)
