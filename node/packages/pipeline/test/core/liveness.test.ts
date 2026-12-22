import { expect, test } from 'vitest'
import { dropped, SECOND, Session } from './session'

const liveness = { kind: 'liveness' } as const

test('the window is a setting', () => {
  const session = Session.opened({ liveness: 10 * SECOND }).read()

  expect(session.only('startTimer').delay).toBe(5 * SECOND)
})

test('a second wait before any frame changes nothing', () => {
  const session = Session.opened().read()
  const before = session.state

  session.read({ after: 5 * SECOND })

  expect(session.out).toEqual([])
  expect(session.state).toBe(before)
})

test('a timer that finds nobody waiting arms nothing more', () => {
  const session = Session.opened()
    .read()
    .hear({ type: 'pong', id: 'x' }, { after: 5 * SECOND })

  session.elapse(liveness, { after: 25 * SECOND })

  expect(session.out).toEqual([])
  expect(session.state.timers.armed).toEqual([])
})

test('a wait that began after the timer was armed is measured from its own start', () => {
  const session = Session.opened().read().hear({ type: 'pong', id: 'x' })
  session.read({ after: 10 * SECOND })

  session.elapse(liveness, { after: 20 * SECOND })

  expect(session.sent()).toEqual([])
  expect(session.only('startTimer').delay).toBe(10 * SECOND)
})

test('a new socket starts with a clean clock', () => {
  const session = Session.opened().read()
  session.elapse(liveness, { after: 30 * SECOND }).fail(dropped)

  session.open()

  expect(session.state.listening).toEqual({ kind: 'notReading' })
  expect(session.state.timers.armed).toEqual([])
})

test('a wait reported while the socket is not open is ignored', () => {
  const session = new Session()
  session.ping()
  const before = session.state

  session.read()

  expect(session.out).toEqual([])
  expect(session.state).toBe(before)
})
