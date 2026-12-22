import { expect, test } from 'vitest'
import { MINUTE, Session, unreachable, urlSource } from './session'

test('a close by the caller goes idle because the caller closed the Pipeline', () => {
  expect(Session.opened().quit().only('goIdle')).toEqual({
    kind: 'goIdle',
    reason: { kind: 'closedByCaller' },
    socket: 'usable',
  })
})

test('a 1000 idle close goes idle because the server closed an idle socket', () => {
  const session = Session.opened().fail({ kind: 'closed', code: 1000, reason: 'idle' })

  expect(session.only('goIdle')).toEqual({ kind: 'goIdle', reason: { kind: 'serverClosedIdle' }, socket: 'failed' })
})

test('a terminal failure goes idle because the Pipeline gave up, with the cause', () => {
  const session = Session.opened().fail({ kind: 'closed', code: 1008, reason: 'unexpected_bytes' })

  expect(session.only('goIdle')).toMatchObject({
    reason: { kind: 'gaveUp', cause: { kind: 'closed', closeCode: 1008, errorCode: 'unexpected_bytes' } },
    socket: 'failed',
  })
})

test('the give-up limit goes idle because the Pipeline gave up, with the last cause', () => {
  const session = Session.opened()
  session.run(urlSource())

  session.fail({ kind: 'closed', code: 1001 }).fail(unreachable, { after: 15 * MINUTE })

  expect(session.only('goIdle')).toMatchObject({
    reason: { kind: 'gaveUp', cause: { kind: 'connection_failed' } },
    socket: 'failed',
  })
})

test('a refused setPop of a reconnect goes idle because the Pipeline gave up, on a socket that still works', () => {
  const session = Session.opened().fail({ kind: 'closed', code: 1001 }).open()

  session.refuse(session.issuedByReconnect(), 'pop_invalid')

  expect(session.only('goIdle')).toMatchObject({
    reason: { kind: 'gaveUp', cause: { kind: 'command_rejected', errorCode: 'pop_invalid' } },
    socket: 'usable',
  })
})
