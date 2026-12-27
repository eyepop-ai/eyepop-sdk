import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { test } from 'node:test'
import { eyepop } from '../../src/index.ts'

const ability = 'eyepop.person:latest'
const photo = await readFile(new URL('../people.jpg', import.meta.url))

const needsKey = { skip: !process.env.EYEPOP_API_KEY && 'EYEPOP_API_KEY is not set', timeout: 60_000 }

test('finds the nine people in a photo', needsKey, async () => {
  const result = await eyepop.run(ability, photo)

  assert.equal(result.predictions[0]?.objects.length, 9)
})

test('a wrong API key throws unauthorized', needsKey, async () => {
  await assert.rejects(eyepop.run(ability, photo, { apiKey: 'wrong' }), { code: 'unauthorized' })
})
