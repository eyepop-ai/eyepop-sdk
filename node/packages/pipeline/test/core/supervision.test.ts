import { expect, test } from 'vitest'
import { dropped, HOUR, MINUTE, SECOND, Session, unreachable, urlSource } from './session'

const expired = { kind: 'closed', code: 1008, reason: 'credential_expired' } as const

test('the backoff doubles with each failure of a series', () => {
  const session = Session.opened()

  const delays = [dropped, unreachable, unreachable].map((failure) =>
    session.fail(failure, { random: 1 }).connectDelay(),
  )

  expect(delays).toEqual([1 * SECOND, 2 * SECOND, 4 * SECOND])
})

test.each([
  [30, 1],
  [29, 4],
])('after a socket was open for %i s the backoff is %i s', (open, delay) => {
  const session = Session.opened().fail(dropped).fail(unreachable).open()

  session.fail(dropped, { after: open * SECOND, random: 1 })

  expect(session.connectDelay()).toBe(delay * SECOND)
})

test('only the first failure of a series reconnects at once for an expired credential', () => {
  const session = Session.opened()

  const first = session.fail(expired, { random: 1 }).connectDelay()
  const second = session.open().fail(expired, { random: 1 }).connectDelay()
  const afterHealth = session
    .open()
    .fail(expired, { after: 31 * SECOND, random: 1 })
    .connectDelay()

  expect([first, second, afterHealth]).toEqual([0, 2 * SECOND, 0])
})

test.each(['upgrade', 'exchange'] as const)('a Retry-After on an %s is the least wait, up to the cap', (kind) => {
  const delays = [30 * SECOND, 6 * HOUR].map((retryAfter) =>
    Session.opened().fail(dropped).fail({ kind, status: 503, retryAfter }, { random: 0 }).connectDelay(),
  )

  expect(delays).toEqual([30 * SECOND, 60 * SECOND])
})

test('an upgrade refusal after another failure of the series exchanges again with backoff', () => {
  const session = Session.opened().fail({ kind: 'upgrade', status: 503 })

  session.fail({ kind: 'upgrade', status: 401 }, { random: 1 })

  expect(session.connectDelay()).toBe(2 * SECOND)
  expect(session.state.credential).toEqual({ kind: 'exchangeOwed' })
})

test('a second upgrade refusal is terminal even after a backoff', () => {
  const session = Session.opened().fail({ kind: 'upgrade', status: 503 }).fail({ kind: 'upgrade', status: 401 })

  session.fail({ kind: 'upgrade', status: 403 })

  expect(session.all('goIdle')).toHaveLength(1)
})

test('a socket that opened gives the next upgrade refusal its retry back', () => {
  const session = Session.opened().fail(dropped).fail({ kind: 'upgrade', status: 401 }).open()

  session.fail(dropped).fail({ kind: 'upgrade', status: 401 })

  expect(session.all('goIdle')).toEqual([])
})

test('sockets that open and fail again and again still reach the give-up limit', () => {
  const session = Session.opened()
  const id = session.run(urlSource())

  for (let minute = 0; minute < 15; minute++) {
    session.fail(dropped, { after: 5 * SECOND }).open({ after: 55 * SECOND })
  }
  session.fail(dropped, { after: 5 * SECOND })

  expect(session.only('closeRun').runId).toBe(id)
})

test('a socket healthy for 30 s starts the give-up clock again', () => {
  const session = Session.opened()
  session.run(urlSource())
  session.fail(dropped).open()

  session.fail(dropped, { after: 16 * MINUTE })

  expect(session.all('closeRun')).toEqual([])
})

test('a resend that went out starts the healthy time', () => {
  const session = Session.opened()
  const id = session.run(urlSource())
  session.refuse(id, 'overloaded').elapse({ kind: 'resend', sourceId: id })

  session.fail(dropped, { after: 30 * SECOND, random: 1 })

  expect(session.connectDelay()).toBe(1 * SECOND)
})

test('the wait for a resend is not healthy time', () => {
  const session = Session.opened()
  const [a, b] = [session.run(urlSource()), session.run(urlSource())]
  session.refuse(a, 'overloaded', { after: 40 * SECOND, random: 1 })

  session.refuse(b, 'overloaded', { after: 31 * SECOND, random: 1 })

  expect(session.only('startTimer').delay).toBe(2 * SECOND)
})

test('cancelling a source that waits for its resend starts the healthy time', () => {
  const session = Session.opened()
  const id = session.run(urlSource())
  session.run(urlSource())
  session.refuse(id, 'overloaded').cancel(id)

  session.fail(dropped, { after: 16 * MINUTE, random: 1 })

  expect(session.all('closeRun')).toEqual([])
  expect(session.connectDelay()).toBe(1 * SECOND)
})

test('cancelling a source that waits for no resend leaves the healthy time alone', () => {
  const session = Session.opened()
  const id = session.run(urlSource())
  session.fail(dropped)
  const before = session.state.series.healthySince

  session.cancel(id, { after: 5 * SECOND })

  expect(session.state.series.healthySince).toBe(before)
})

test('the delay a Run is told is a whole number of milliseconds', () => {
  const session = Session.opened()
  session.run(urlSource())

  session.fail(dropped, { random: 0.123_456_7 })

  expect(session.only('deliver').message).toMatchObject({ type: 'reconnecting', attempt: 1, delay: 123 })
})

test('a live source refused with overloaded past the give-up limit is still sent again', () => {
  const session = Session.opened({ giveUpDuration: 10 * SECOND })
  const id = session.run(urlSource({ live: true }))
  session.refuse(id, 'overloaded').elapse({ kind: 'resend', sourceId: id })

  session.refuse(id, 'overloaded', { after: 20 * SECOND }).elapse({ kind: 'resend', sourceId: id })

  expect(session.sent()).toMatchObject([{ type: 'setSource', id }])
})

test('a 1000 close for a reason other than idle is retried even with no work', () => {
  const session = Session.opened().fail({ kind: 'closed', code: 1000, reason: 'going away' })

  expect(session.all('goIdle')).toEqual([])
  expect(session.state.phase).toBe('backingOff')
})
