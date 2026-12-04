import { readFileSync } from 'node:fs'
import { expect, test } from 'vitest'
import { publicNames } from '../src/protocol'

test('the package entry point exports exactly the types the schemas make public', () => {
  const entry = readFileSync(new URL('../src/index.ts', import.meta.url), 'utf8')
  const exported = /export type \{([^}]*)\} from '\.\/protocol'/.exec(entry)?.[1] ?? ''

  expect(
    exported
      .split(',')
      .map((name) => name.trim())
      .filter(Boolean)
      .sort(),
  ).toEqual([...publicNames].sort())
})
