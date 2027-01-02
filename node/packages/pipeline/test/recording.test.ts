import assert from 'node:assert/strict'
import { test } from 'node:test'
import { setImmediate as settle, setTimeout as sleep } from 'node:timers/promises'
import type { Dependencies } from '../src/context.ts'
import { createEyePop } from '../src/eyepop.ts'
import type { Config, PredictedObject, Recording } from '../src/index.ts'

function recordingWith(answer: (read: number) => Response, config?: Config, env = { EYEPOP_API_KEY: 'key' }) {
  const reads: Request[] = []
  const dependencies: Dependencies = {
    WebSocket,
    env,
    now: () => Date.now(),
    random: () => 0,
    timers: globalThis,
    fetch: async (input, init) => {
      const request = new Request(input, init)
      if (request.url.includes('/authenticate')) return Response.json({ access_token: 'token', expires_in: 3600 })
      reads.push(request)
      return answer(reads.length)
    },
  }
  const recording = createEyePop(dependencies).recording('v1.abc', config)
  return { recording, reads }
}

const refusal =
  (status: number, reason: string, headers = {}) =>
  () =>
    Response.json({ error: 'media unavailable', reason, message: 'in words' }, { status, headers })

test('a frame is one request with the token, for its moment and the whole pixels around its box', async () => {
  const jpeg = new Uint8Array([1, 2])
  const headers = { 'Content-Type': 'image/jpeg', 'X-Milli-Compute-Units': '3' }
  const { recording, reads } = recordingWith(() => new Response(jpeg, { headers }))

  const person: PredictedObject = { classLabel: 'person', x: 20.8, y: 226.9, width: 215.7, height: 631.9 }
  const { image, computeUnits } = await recording.frame(1_500_000_000, { box: person, maxWidth: 640 })

  const sent = reads.map((read) => [read.method, decodeURIComponent(read.url), read.headers.get('Authorization')])
  const url =
    'https://pipeline.eyepop.ai/api/v1/media/v1.abc/frame?timestamp=1500000000&bbox=20,226,217,633&maxWidth=640'
  assert.deepEqual(sent, [['GET', url, 'Bearer token']])
  assert.deepEqual([image.type, await image.bytes(), computeUnits], ['image/jpeg', jpeg, 0.003])
})

test('a box without a size fails the read and sends nothing', async () => {
  const { recording, reads } = recordingWith(() => Response.json({}))

  await assert.rejects(recording.frame(0, { box: { x: 1, y: 2 } }), { code: 'invalid_request' })

  assert.equal(reads.length, 0)
})

test('a clip has its real bounds, and streams for longer than a try may take', async () => {
  const slowVideo = new ReadableStream({
    async start(controller) {
      controller.enqueue(new Uint8Array([1]))
      await sleep(60)
      controller.enqueue(new Uint8Array([2]))
      controller.close()
    },
  })
  const headers = { 'X-Start-Ns': '90', 'X-End-Ns': '210', 'X-Milli-Compute-Units': '1500' }
  const { recording, reads } = recordingWith(() => new Response(slowVideo, { headers }), { timeoutMs: 30 })

  const { video, ...clip } = await recording.clip(100, 200)
  const bytes = await new Response(video).bytes()

  assert.equal(new URL(reads[0]?.url ?? '').search, '?start=100&end=200')
  assert.deepEqual(clip, { start: 90, end: 210, computeUnits: 1.5 })
  assert.deepEqual([bytes, reads[0]?.signal.aborted], [new Uint8Array([1, 2]), false])
})

test('range gives the moments EyePop holds', async () => {
  const { recording } = recordingWith(() => Response.json({ start_ns: 0, end_ns: 5 }))

  assert.deepEqual(await recording.range(), { start: 0, end: 5 })
})

test('datasetStatus gives the status as EyePop sends it', async () => {
  const status = { datasetUuid: 'uuid', chunks: { pending: 1, done: 2, dropped: 0 }, endedAt: null }
  const { recording, reads } = recordingWith(() => Response.json(status))

  assert.deepEqual(await recording.datasetStatus(), status)
  assert.ok(reads[0]?.url.endsWith('/v1.abc/dataset'))
})

const reads: [string, (recording: Recording) => Promise<unknown>][] = [
  ['range', (recording) => recording.range()],
  ['clip', (recording) => recording.clip(0, 1)],
  ['datasetStatus', (recording) => recording.datasetStatus()],
]
for (const [name, read] of reads) {
  test(`${name} throws unexpected_answer for an answer that is not one`, async () => {
    const range = { start_ns: '0', end_ns: '5' }
    const headers = { 'X-Start-Ns': '', 'X-End-Ns': 'later' }
    const { recording } = recordingWith(() => Response.json(range, { headers }))

    await assert.rejects(read(recording), { code: 'unexpected_answer' })
  })
}

test("a refusal's code is its reason, and the read is not tried again", async () => {
  const { recording, reads } = recordingWith(refusal(410, 'media_expired'))

  await assert.rejects(recording.frame(0), { code: 'media_expired' })

  assert.equal(reads.length, 1)
})

test('a read that fails at EyePop is tried again', async () => {
  const { recording, reads } = recordingWith((read) =>
    read === 1 ? refusal(502, 'media_cache_unreachable')() : Response.json({ start_ns: 0, end_ns: 5 }),
  )

  await recording.range()

  assert.equal(reads.length, 2)
})

test('a moment that is not recorded yet is tried again for 30 seconds', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout', 'Date'] })
  const { recording, reads } = recordingWith(refusal(425, 'media_not_yet_available', { 'Retry-After': '10' }))
  const failures: string[] = []
  recording.frame(0).catch(({ code }) => failures.push(code))

  for (let seconds = 0; seconds < 60; seconds++) {
    await settle()
    t.mock.timers.tick(1000)
  }

  assert.deepEqual([reads.length, failures], [4, ['media_not_yet_available']])
})

test('a missing API key fails the read, not recording()', async () => {
  const { recording } = recordingWith(() => Response.error(), {}, { EYEPOP_API_KEY: '' })

  await assert.rejects(recording.range(), { code: 'missing_api_key' })
})
