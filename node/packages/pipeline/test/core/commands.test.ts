import { expect, test } from 'vitest'
import { anotherPop, dropped, Session, unreachable, uploadSource, bytes, urlSource } from './session'

test('the options of a source reach the wire', () => {
  const session = Session.opened()

  session.run({
    media: { kind: 'asset', assetUuid: 'uuid-1' },
    options: { fps: '5', live: true, roi: { type: 'rectangle', x: 0, y: 0, width: 1, height: 1, raw: {} } },
  })

  expect(session.sent()).toEqual([
    {
      type: 'setSource',
      id: '2',
      assetUuid: 'uuid-1',
      fps: '5',
      live: true,
      roi: { type: 'rectangle', x: 0, y: 0, width: 1, height: 1 },
    },
  ])
})

test('a source with no options sends none', () => {
  const session = Session.opened()

  session.run(urlSource({ live: false, mode: 'queue' }))

  expect(session.sent()).toEqual([{ type: 'setSource', id: '2', url: 'https://example.com/a.jpg' }])
})

test('a completed command carries the whole answer', () => {
  const session = Session.opened()
  const id = session.feed({ kind: 'getGraph', format: 'dot', verbose: true }).issued()

  session.hear({ type: 'result', id, graph: 'digraph {}' })

  expect(session.only('completed').answer.raw).toEqual({ type: 'result', id, graph: 'digraph {}' })
})

test.each([{ type: 'from-the-future' }, { type: 'done' }, { type: 'dropped', id: '999', count: 1 }])(
  'a message that concerns no Run is ignored: $type',
  (message) => {
    expect(Session.opened().hear(message).out).toEqual([])
  },
)

test('an error with no id becomes the last error and reaches no Run', () => {
  const session = Session.opened()
  session.run(urlSource())

  session.hear({ type: 'error', error: 'internal', message: 'boom' })

  expect(session.out).toEqual([])
  expect(session.state.diagnostics.lastError).toMatchObject({
    kind: 'command_rejected',
    errorCode: 'internal',
    message: expect.stringContaining('boom'),
  })
})

test('a message that arrives while the Pipeline backs off is dropped', () => {
  const session = Session.opened()
  const id = session.run(urlSource())
  session.fail(dropped)

  expect(session.hear({ type: 'dropped', id, count: 1 }).out).toEqual([])
})

test('the result of the setPop a reconnect sent completes no command', () => {
  const session = Session.opened().fail(dropped).open()

  session.hear({ type: 'result', id: session.issuedByReconnect() })

  expect(session.out).toEqual([])
  expect(session.state.pending).toEqual([])
})

test('a second reconnect does not repeat the setPop of the first', () => {
  const session = Session.opened().fail(dropped).open().fail(dropped).open()

  expect(session.sent()).toHaveLength(1)
})

test('a socket that opens when one is open already is not accepted', () => {
  expect(Session.opened().report({ kind: 'opened' }).out).toEqual([])
})

test('a source opened after the first pop was refused ends with that error', () => {
  const session = new Session()
  const id = session.setPop()
  session.open().refuse(id, 'pop_invalid')

  session.run(urlSource())

  expect(session.runError()).toMatchObject({ kind: 'command_rejected', errorCode: 'pop_invalid' })
  expect(session.state.sources).toEqual([])
})

test('a ping refused while no pop is held does not block the commands after it', () => {
  const session = new Session()
  const refused = session.ping()
  session.open().refuse(refused, 'unsupported')

  session.ping()

  expect(session.sent()).toMatchObject([{ type: 'ping' }])
})

test('a pipeline that stops while a setPop is pending leaves a ping pending', () => {
  const session = Session.opened()
  const ping = session.ping()
  const setPop = session.setPop()

  session.fail({ kind: 'closed', code: 1011, reason: 'pipeline_stopped' })

  expect(session.only('commandFailed').commandId).toBe(setPop)
  expect(session.state.pending.map(({ command }) => command.id)).toEqual([ping])
})

test('quit does not report the setPop a reconnect sent as failed', () => {
  const session = Session.opened().fail(dropped).open()
  const ping = session.ping()

  session.quit()

  expect(session.only('commandFailed').commandId).toBe(ping)
})

test('a command given while the Pipeline backs off asks for no second connect', () => {
  const session = Session.opened().fail(dropped)

  session.ping()

  expect(session.out).toHaveLength(1)
  expect(session.state.phase).toBe('backingOff')
})

test.each([
  { type: 'result', id: 'no-such-id' },
  { type: 'pong', id: 'no-such-id' },
  { type: 'credit', id: 'no-such-id', bytes: 1000 },
  { type: 'send', id: 'no-such-id', credit: 1000 },
])('a $type for an id that is not open leaves the state as it is', (message) => {
  const session = Session.opened()
  session.ping()
  session.run(uploadSource(bytes(9 * 1024 * 1024)))
  const before = session.state

  session.hear(message)

  expect(session.out).toEqual([])
  expect(session.state).toBe(before)
})

test('cancelling an id that is not open leaves the state as it is', () => {
  const session = Session.opened()
  session.run(urlSource())
  const before = session.state

  session.cancel('no-such-id')

  expect(session.out).toEqual([])
  expect(session.state).toBe(before)
})

test('a connect from idle gives an upgrade refusal its retry back', () => {
  const session = new Session()
  session.ping()
  session.fail({ kind: 'upgrade', status: 401 }).fail({ kind: 'upgrade', status: 401 })
  expect(session.state.phase).toBe('idle')
  session.ping()

  session.fail({ kind: 'upgrade', status: 401 })

  expect(session.only('connect').token).toBe('exchanged')
})

test('a setPop issued from idle after a give-up connects again', () => {
  const session = Session.opened()
  session.fail({ kind: 'exchange', status: 401 })
  expect(session.state.phase).toBe('idle')

  session.feed({ kind: 'setPop', pop: anotherPop })

  expect(session.all('connect')).toHaveLength(1)
})

test('an unreachable server fails no command while the Pipeline retries', () => {
  const session = new Session()
  session.ping()

  session.fail(unreachable)

  expect(session.all('commandFailed')).toEqual([])
})

test('a setPop refused while a pop is held does not block the commands after it', () => {
  const session = Session.opened()
  session.refuse(session.setPop(), 'pop_invalid')

  session.ping()

  expect(session.sent()).toMatchObject([{ type: 'ping' }])
})

test('a second cancel sends no second stopSource', () => {
  const session = Session.opened()
  const id = session.run(urlSource())
  const before = session.cancel(id).state
  expect(session.sent()).toEqual([{ type: 'stopSource', id }])

  session.cancel(id)

  expect(session.out).toEqual([])
  expect(session.state).toBe(before)
})
