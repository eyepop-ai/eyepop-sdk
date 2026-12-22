import { expect, test } from 'vitest'
import { abilityName, type AbilityNameResult, type WireName } from '../../src/core/ability'
import { loadFixture, replay, type FixtureCase } from './fixtures'

interface AbilityCase extends FixtureCase {
  readonly value: string
  readonly sends?: WireName
  readonly error?: { readonly kind: string }
}

const cases: readonly AbilityCase[] = loadFixture('ability.json')

replay(cases, ({ value, sends, error }) => {
  const got = JSON.stringify(outcomeOf(abilityName(value)))
  const want = JSON.stringify(sends ?? error)
  return got === want ? '' : `gives ${got}, want ${want}`
})

function outcomeOf(result: AbilityNameResult): WireName | { readonly kind: string } {
  return result.kind === 'named' ? result.name : { kind: result.error.kind }
}

test('a refused name is told to add a tag', () => {
  expect(abilityName('eyepop.person')).toMatchObject({
    error: { message: expect.stringContaining('add one, such as eyepop.person:latest') },
  })
})
