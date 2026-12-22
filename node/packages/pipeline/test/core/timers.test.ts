import { expect, test } from 'vitest'
import { dropped, Session, unreachable, urlSource } from './session'

function waitingToResend() {
  const session = Session.opened()
  const id = session.run(urlSource())
  session.refuse(id, 'overloaded')
  return { session, id, timer: session.timerId({ kind: 'resend', sourceId: id }) }
}

test('a timer armed again gets a new id', () => {
  const { session, id, timer } = waitingToResend()

  session.elapse({ kind: 'resend', sourceId: id }).refuse(id, 'overloaded')

  expect(session.timerId({ kind: 'resend', sourceId: id })).not.toBe(timer)
})

test('a run-out of a timer the state does not hold changes nothing', () => {
  const { session } = waitingToResend()
  const before = session.state

  session.feed({ kind: 'elapsed', timerId: 999 })

  expect(session.out).toEqual([])
  expect(session.state).toBe(before)
})

test('a resend a reconnect already covered is not sent twice', () => {
  const { session, timer } = waitingToResend()
  session.fail(dropped).open()

  session.feed({ kind: 'elapsed', timerId: timer })

  expect(session.out).toEqual([])
})

test('a reconnect cancels a resend before it starts the backoff', () => {
  const { session } = waitingToResend()

  session.fail(dropped)

  expect(session.out.map(({ kind }) => kind)).toEqual(['cancelTimer', 'closeSocket', 'deliver', 'startTimer'])
})

test('a backoff that runs out twice asks for one connect', () => {
  const session = Session.opened().fail(dropped)
  const timerId = session.timerId({ kind: 'backoff' })
  session.feed({ kind: 'elapsed', timerId })

  session.feed({ kind: 'elapsed', timerId })

  expect(session.out).toEqual([])
})

test.each([{ kind: 'opened' }, { kind: 'failed', failure: unreachable }] as const)(
  'what a connect reports while the Pipeline backs off changes nothing: $kind',
  (report) => {
    const session = Session.opened().fail(dropped)
    const before = session.state

    session.report(report)

    expect(session.out).toEqual([])
    expect(session.state).toBe(before)
  },
)
