import { expect, test } from 'vitest'
import { dropped, HOUR, MINUTE, SECOND, Session, urlSource } from './session'

const live = urlSource({ live: true })

function liveSession(lifetime: number, tokenMargin = MINUTE): Session {
  const session = new Session({ tokenMargin })
  session.run(live)
  return session.exchanged(lifetime).open()
}

test('the first connect exchanges the key', () => {
  const session = new Session()

  session.ping()

  expect(session.only('connect').token).toBe('exchanged')
})

test.each([
  [61, 60, 'held'],
  [60, 60, 'held'],
  [59, 60, 'exchanged'],
  [-5, 60, 'exchanged'],
  [11, 10, 'held'],
  [9, 10, 'exchanged'],
])('a token with %i s left under a margin of %i s is %s for a connect', (left, margin, token) => {
  const session = liveSession(left * SECOND, margin * SECOND)

  session.fail(dropped, { random: 0 })

  expect(session.only('connect').token).toBe(token)
})

test('the margin is judged when the backoff ends, not when it began', () => {
  const session = liveSession(100 * SECOND).fail(dropped, { random: 1 })

  session.elapse({ kind: 'backoff' }, { after: 41 * SECOND })

  expect(session.only('connect').token).toBe('exchanged')
})

test('an exchange a failure demanded stays owed when the exchange itself is retried', () => {
  const session = liveSession(HOUR).fail(dropped, { random: 0 }).fail({ kind: 'upgrade', status: 401 })

  session.fail({ kind: 'exchange', status: 503 }, { random: 1 }).elapse({ kind: 'backoff' })

  expect(session.only('connect').token).toBe('exchanged')
})

test('an exchange a failure demanded is paid once a token arrives', () => {
  const session = liveSession(HOUR).fail(dropped, { random: 0 }).fail({ kind: 'upgrade', status: 401 })
  session.elapse({ kind: 'backoff' }).exchanged(HOUR).open()

  session.fail(dropped, { random: 0 })

  expect(session.only('connect').token).toBe('held')
})

test('a token that arrives after the close is ignored', () => {
  const session = new Session()
  session.ping()
  const before = session.quit().state

  expect(session.exchanged(HOUR).state).toBe(before)
})
