import { expect, test } from 'vitest'
import { Session } from './session'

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
