import { expect, test, vi } from 'vitest'
import { findSource } from '../../src/core/runs'
import { RandomWaitingRun, type Server } from './random-waiting-run'

const SEEDS = 2000
const REPEATED_ANSWER_SEEDS = 500

// Thousands of runs per test: a slow CI machine needs more than the default 5 seconds.
vi.setConfig({ testTimeout: 30_000 })

function violations(
  seeds: number,
  server: Server,
  violationIn: (run: RandomWaitingRun) => string | undefined,
): string | undefined {
  for (let seed = 1; seed <= seeds; seed++) {
    const violation = new RandomWaitingRun(seed, server).firstViolation(violationIn)
    if (violation !== undefined) return `seed ${seed}: ${violation}`
  }
  return undefined
}

test('the waiting list is never stranded', () => {
  expect(violations(SEEDS, 'legal', stranded)).toBeUndefined()
})

test('the waiting list always holds open sources, each once', () => {
  expect(violations(SEEDS, 'legal', inconsistent)).toBeUndefined()
})

test('sources the server never accepted stay in the order they joined the waiting list', () => {
  expect(violations(SEEDS, 'legal', outOfOrder)).toBeUndefined()
})

test('no setSource is sent twice on a socket', () => {
  expect(violations(SEEDS, 'legal', ({ doubleSend }) => doubleSend)).toBeUndefined()
})

// With answers no server gives, the list may wait for something the other properties do not know of.
test('no setSource is sent twice on a socket when the server repeats answers', () => {
  expect(violations(REPEATED_ANSWER_SEEDS, 'repeatsAnswers', ({ doubleSend }) => doubleSend)).toBeUndefined()
})

function stranded(run: RandomWaitingRun): string | undefined {
  const { phase, waiting, timers, sources } = run.state
  if (phase !== 'open' || waiting.waiters.length === 0) return undefined
  const { probe } = waiting
  const isMoving =
    probe === undefined
      ? timers.armed.some(({ purpose }) => purpose.kind === 'waiting') ||
        sources.some(({ id, send }) => send === 'sentAgain' && run.isBeingSent(id))
      : run.isBeingSent(probe) ||
        timers.armed.some(({ purpose }) => purpose.kind === 'resend' && purpose.sourceId === probe)
  return isMoving ? undefined : `sources wait on an open socket and nothing will send the head (probe ${probe})`
}

function inconsistent({ state }: RandomWaitingRun): string | undefined {
  const { waiters, probe } = state.waiting
  const ids = waiters.map(({ id }) => id)
  if (new Set(ids).size !== ids.length) return 'a source is in the waiting list twice'
  if (ids.some((id) => findSource(state, id) === undefined)) return 'a waiting source is not open'
  if (probe !== undefined && !ids.includes(probe)) return 'the head being sent is not in the waiting list'
  // The mark makes the head wait for an answer. A waiting source is sent only as the head, so it would wait for itself.
  if (ids.some((id) => findSource(state, id)?.send === 'sentAgain')) return 'a waiting source is marked as sent again'
  return undefined
}

function outOfOrder({ state, joinOrder }: RandomWaitingRun): string | undefined {
  const joins = state.waiting.waiters
    .filter(({ id }) => findSource(state, id)?.accepted === false)
    .map(({ id }) => joinOrder.get(id) ?? -1)
  const isInOrder = joins.every((join, index) => index === 0 || join > (joins[index - 1] ?? -1))
  return isInOrder ? undefined : `sources the server never accepted are out of order: ${joins.join(', ')}`
}
