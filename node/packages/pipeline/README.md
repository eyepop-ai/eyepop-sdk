# EyePop for TypeScript

Find things in photos, videos and livestreams, in Node 24 or later or in a browser. Not released yet.

## A photo

Set `EYEPOP_API_KEY`, then:

```ts
import { readFile } from 'node:fs/promises'
import { eyepop } from '@eyepop.ai/pipeline'

const result = await eyepop.run('eyepop.person:latest', await readFile('photo.jpg'))
console.log(result.predictions)
```

The first argument is an ability name or a whole `Pop`. The second is what to look at.

## A video or a livestream

Pass a path or an address, and listen for each result:

```ts
const run = eyepop
  .run('eyepop.person:latest', 'rtsp://front-door')
  .on('result', (result) => console.log(result.predictions))
  .on('error', (error) => console.error(error.message))

run.stop()
```

## Many photos

```ts
const results = await eyepop.run('eyepop.person:latest', [photo1, photo2])
```

## A pipeline to keep

```ts
const pipeline = eyepop.connect('eyepop.person:latest')
const result = await pipeline.run(photo)
pipeline.close()
```

## In a browser

Pass a JWT, never an API key:

```ts
await eyepop.run('eyepop.person:latest', file, { jwt })
```

## Settings

The optional last argument overrides the environment:

| Setting       | Environment variable  | Default                      |
| ------------- | --------------------- | ---------------------------- |
| `apiKey`      | `EYEPOP_API_KEY`      |                              |
| `jwt`         |                       |                              |
| `accountUuid` | `EYEPOP_ACCOUNT_UUID` | the key's account            |
| `pipelineUrl` | `EYEPOP_URL`          | `https://pipeline.eyepop.ai` |
| `timeoutMs`   |                       | 900000                       |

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
