import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { test } from 'node:test'
import { eyepop, type Run } from '../src/index.ts'

const ability = 'eyepop.person:latest'
const photo = await readFile(new URL('people.jpg', import.meta.url))
const linkToPhoto =
  'https://raw.githubusercontent.com/eyepop-ai/eyepop-sdk/52a31ba84b21608bf145b2d3a54a3cfdb854d941/node/packages/pipeline/live/people.jpg'
const livestream = process.env.EYEPOP_TEST_LIVESTREAM ?? ''

const needsKey = { skip: !process.env.EYEPOP_API_KEY && 'EYEPOP_API_KEY is not set', timeout: 60_000 }
const needsLivestream = { ...needsKey, skip: needsKey.skip || (!livestream && 'EYEPOP_TEST_LIVESTREAM is not set') }

test('finds the nine people in a photo', needsKey, async () => {
  const result = await eyepop.run(ability, photo)

  assert.equal(result.predictions[0]?.objects.length, 9)
})

test('a wrong API key throws unauthorized', needsKey, async () => {
  await assert.rejects(eyepop.run(ability, photo, { apiKey: 'wrong' }), { code: 'unauthorized' })
})

test('finds the nine people in a photo behind a link', needsKey, async () => {
  let people = 0
  const run = eyepop.run(ability, linkToPhoto).on('result', (result) => {
    people += result.predictions[0]?.objects.length ?? 0
  })
  await ended(run)

  assert.equal(people, 9)
})

test('one pipeline plays a livestream twice and takes a photo', needsLivestream, async () => {
  const pipeline = eyepop.connect(ability)

  await playFiveResults(pipeline.run(livestream))
  await playFiveResults(pipeline.run(livestream))
  const result = await pipeline.run(photo)
  pipeline.close()

  assert.equal(result.predictions[0]?.objects.length, 9)
})

async function playFiveResults(run: Run) {
  let results = 0
  run.on('result', () => {
    results += 1
    if (results === 5) run.stop()
  })
  await ended(run)

  assert.equal(results, 5)
}

function ended(run: Run) {
  return new Promise((resolve, reject) => {
    run.on('end', resolve).on('error', reject)
  })
}
