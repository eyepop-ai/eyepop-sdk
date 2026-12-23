import { expect, test } from 'vitest'
import { eyepop, type Result } from '../src/index.ts'
import people from './people.jpg?inline'

const { EYEPOP_API_KEY: apiKey, EYEPOP_URL: pipelineUrl } = import.meta.env
const photo = await (await fetch(people)).blob()

test('finds the nine people in a photo', async () => {
  const { predictions } = await eyepop.run('eyepop.person:latest', photo, { apiKey, pipelineUrl })

  expect(predictions.flatMap(({ objects }) => objects)).toHaveLength(9)
})

test('a wrong API key throws unauthorized', async () => {
  const run = eyepop.run('eyepop.person:latest', photo, { apiKey: 'wrong', pipelineUrl })

  await expect(run).rejects.toMatchObject({ code: 'unauthorized' })
})

test('finds the nine people in a photo behind a link, over a socket', async () => {
  const link = 'https://raw.githubusercontent.com/eyepop-ai/eyepop-sdk/main/node/packages/pipeline/live/people.jpg'
  const results: Result[] = []

  await new Promise<void>((resolve, reject) => {
    eyepop
      .run('eyepop.person:latest', link, { apiKey, pipelineUrl })
      .on('result', (result) => results.push(result))
      .on('end', resolve)
      .on('error', reject)
  })

  expect(results.flatMap(({ predictions }) => predictions).flatMap(({ objects }) => objects)).toHaveLength(9)
})
