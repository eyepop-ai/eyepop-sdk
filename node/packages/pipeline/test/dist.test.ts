import { readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { expect, test } from 'vitest'

const { version } = JSON.parse(readFileSync(new URL('../package.json', import.meta.url), 'utf8'))

// dist exists only after a build, which typecheck does not run, so import it by a runtime URL, not a typed path.
const esmEntry = new URL('../dist/index.js', import.meta.url).href

test('ESM build reports the stamped version', async () => {
  const m = await import(esmEntry)
  expect(m.eyepop.version()).toBe(version)
})

test('CJS build reports the stamped version', () => {
  const m = createRequire(import.meta.url)('../dist/index.cjs')
  expect(m.eyepop.version()).toBe(version)
})
