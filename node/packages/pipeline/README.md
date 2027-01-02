# EyePop for TypeScript

Find things in photos, videos and livestreams, in Node 24 or later or in a browser.

## Install

```sh
npm install @eyepop.ai/pipeline
```

## A photo

Set `EYEPOP_API_KEY`, then:

```ts
import { readFile } from 'node:fs/promises'
import { eyepop } from '@eyepop.ai/pipeline'

const result = await eyepop.run('eyepop.person:latest', await readFile('photo.jpg'))
console.log(result.predictions)
```

The first argument is an ability name or a whole `Pop`. The second is what to look at: a `File`, a `Blob` or bytes, or `{ assetUuid }` for an image asset of a dataset.

Every run gives each answer as a `Result`, the same shape for every source:

```js
{
  source: photo, // what you passed in
  predictions: [
    {
      seconds: 0,
      source_width: 1400,
      source_height: 872,
      objects: [{ classLabel: 'person', confidence: 0.94, x: 20.8, y: 226.9, width: 215.7, height: 631.9 }],
    },
  ],
  computeUnits: 0.001,
}
```

`objects` is always a list, empty when nothing was found.

## A video or a livestream

Pass a path, such as `'clip.mp4'`, or an address, such as `'rtsp://front-door'` or `'https://example.com/clip.mp4'`, and listen for each result:

```ts
const run = eyepop
  .run('eyepop.person:latest', 'rtsp://front-door')
  .on('result', (result) => console.log(result.predictions))
  .on('end', (end) => console.log(end.reason, end.computeUnits))
  .on('error', (error) => console.error(error.message))

// later
run.stop()
```

A run ends with one `end` or one `error`, never both. A livestream plays until `stop()`, and reconnects by itself when the connection drops.

## Many photos

```ts
const results = await eyepop.run('eyepop.person:latest', [photo1, photo2])
```

Results come in the same order. A photo that failed has its `error` on its `Result`, and costs the others nothing.

## A whole Pop

```ts
import { eyepop, type Pop } from '@eyepop.ai/pipeline'

const pop: Pop = {
  components: [
    {
      type: 'inference',
      ability: 'eyepop.person:latest',
      forward: {
        operator: { type: 'crop' },
        targets: [{ type: 'inference', ability: 'eyepop.person.2d-body-points:latest' }],
      },
    },
  ],
}

const result = await eyepop.run(pop, photo)
```

This finds each person, crops them and finds the points of their body.

## A pipeline to keep

```ts
const pipeline = eyepop.connect('eyepop.person:latest')
const result = await pipeline.run(photo)
pipeline.run('rtsp://front-door').on('result', (result) => console.log(result.predictions))
pipeline.close()
```

`close()` stops every run of the pipeline.

## A recording

Set `mediaCacheSeconds` to record a video or a livestream and keep its last seconds:

```ts
const run = eyepop
  .run('eyepop.person:latest', { media: 'rtsp://front-door', mediaCacheSeconds: 3600 })
  .on('result', (result) => console.log(result.mediaId))
```

Each `Result` then has a `mediaId`. Read the recording back from a `result`, during the run or later:

```ts
import { writeFile } from 'node:fs/promises'

const recording = eyepop.recording(result.mediaId!)
const { timestamp, objects } = result.predictions[0]!

const { end } = await recording.range() // what EyePop holds now
const { image } = await recording.frame(timestamp!, { box: objects[0]! }) // a JPEG of the first person
const { video } = await recording.clip(end - 10e9, end) // an MP4 of the last 10 seconds
await writeFile('clip.mp4', video)
```

Times are nanoseconds, as the `timestamp` of a prediction. Leave `box` out for the whole frame. A clip is at most 5 minutes long. A moment that is not recorded yet is tried again for up to 30 seconds. A livestream that reconnects starts a new recording, with a new `mediaId`.

With `dataset: { uuid }`, the recording and its predictions are also kept in a dataset, and `recording.datasetStatus()` says how the upload is doing. A photo can be kept in a dataset this way too, but cannot be read back with `recording`.

## In a browser

Pass a JWT, never an API key:

```ts
await eyepop.run('eyepop.person:latest', file, { jwt })
```

## Settings

The optional last argument overrides the environment:

| Setting       | Environment variable  | Default                               |
| ------------- | --------------------- | ------------------------------------- |
| `apiKey`      | `EYEPOP_API_KEY`      |                                       |
| `jwt`         | `EYEPOP_JWT`          |                                       |
| `accountUuid` | `EYEPOP_ACCOUNT_UUID` | the key's account                     |
| `pipelineUrl` | `EYEPOP_URL`          | `https://pipeline.eyepop.ai`          |
| `authUrl`     | `EYEPOP_AUTH_URL`     | picked from `pipelineUrl`             |
| `timeoutMs`   |                       | 900000, how long the SDK keeps trying |

A `jwt` wins over an `apiKey`.

## Errors

Every failure is an `EyePopError` with a `code` and a `message`. The SDK tries again by itself when EyePop is busy or the network drops.

```ts
import { EyePopError } from '@eyepop.ai/pipeline'

try {
  await eyepop.run('eyepop.person:latest', photo)
} catch (error) {
  if (error instanceof EyePopError) console.error(error.code, error.message)
}
```
