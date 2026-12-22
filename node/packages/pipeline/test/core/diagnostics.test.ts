import { expect, test } from 'vitest'
import { dropped, Session, urlSource } from './session'

test('a malformed frame is counted with its reason and leaves the socket open', () => {
  const session = Session.opened()

  session.report({ kind: 'malformed', reason: 'not JSON' }).report({ kind: 'malformed', reason: 'missing id' })

  expect(session.out).toEqual([])
  expect(session.state.diagnostics).toMatchObject({ malformed: 2, lastMalformed: 'missing id' })
  expect(session.state.phase).toBe('open')
})

test('a malformed frame after the socket closed is not counted', () => {
  const session = Session.opened().fail(dropped)

  session.report({ kind: 'malformed', reason: 'late' })

  expect(session.state.diagnostics.malformed).toBe(0)
})

test('the error a Run ends with is the last error, and a normal end keeps it', () => {
  const session = Session.opened()
  const refused = session.run(urlSource())
  const finished = session.run(urlSource())
  session.refuse(refused, 'invalid_request')

  session.hear({ type: 'end', id: finished, reason: 'eos' })

  expect(session.state.diagnostics.lastError?.errorCode).toBe('invalid_request')
})

test('a command refused after the close makes closed the last error', () => {
  const session = Session.opened().quit()

  session.ping()

  expect(session.state.diagnostics.lastError?.kind).toBe('closed')
})
