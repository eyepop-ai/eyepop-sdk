import { expect, test } from 'vitest'
import { defaultSettings } from '../../src/core/settings'
import { dropped, MINUTE, SECOND, Session, urlSource } from './session'

test('by default 256 sources wait, a finite one for 15 minutes without progress', () => {
  expect(defaultSettings).toMatchObject({ waitingLimit: 256, waitBound: 15 * MINUTE })
})

test('a source sent again that is cancelled and ends before its answer lets the head go', () => {
  const session = Session.opened()
  const [resent, waiter] = [session.run(urlSource()), session.run(urlSource())]
  session.refuse(waiter, 'queue_full').fail(dropped).open()
  session.cancel(resent)

  session.hear({ type: 'end', id: resent, reason: 'stopped' })

  expect(session.sent()).toMatchObject([{ type: 'setSource', id: waiter }])
})

function headBeingSent() {
  const session = Session.opened()
  const head = session.run(urlSource())
  session.refuse(head, 'queue_full')
  const behind = session.run(urlSource())
  session.elapse({ kind: 'waiting' }, { after: 10 * SECOND })
  expect(session.state.waiting.probe).toBe(head)
  return { session, head, behind }
}

test('a refusal of a source behind the head changes nothing', () => {
  const { session, behind } = headBeingSent()
  const before = session.state

  session.refuse(behind, 'queue_full')

  expect(session.out).toEqual([])
  expect(session.state).toBe(before)
})

test('a drop of the socket keeps the list and forgets that its head was being sent', () => {
  const { session, head, behind } = headBeingSent()

  session.fail(dropped)

  expect(session.state.waiting.probe).toBeUndefined()
  expect(session.state.waiting.waiters.map(({ id }) => id)).toEqual([head, behind])
})

test('a preempting source ends a head that was cancelled with stopped, not preempted', () => {
  const { session, head, behind } = headBeingSent()
  session.cancel(head)

  session.run(urlSource({ mode: 'preempt' }))

  expect(session.all('closeRun').map(({ runId }) => runId)).toEqual([head, behind])
  expect(session.endReasons()).toEqual(['stopped', 'preempted'])
})
