# EyePop for TypeScript

Find things in photos and livestreams, from a browser or Node 24 or later. Not released yet.

Set `EYEPOP_API_KEY`, then:

```ts
import { readFile } from 'node:fs/promises'
import { eyepop } from '@eyepop.ai/pipeline'

const { predictions } = await eyepop.run('eyepop.person:latest', await readFile('photo.jpg'))

for (const { objects } of predictions) console.log(objects)
```

The first argument is a Pop: what to look for. It is the name of an ability, or a whole Pop as JSON. This one finds people, crops to each of them, and finds the points of their body:

```ts
import type { Pop } from '@eyepop.ai/pipeline'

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
```

The second is what to look at. A photo is a `File`, a `Blob` or its bytes, and you `await` it.

## Livestreams

Pass an address, and listen:

```ts
const run = eyepop
  .run('eyepop.person:latest', 'rtsp://front-door')
  .on('result', ({ predictions }) => console.log(predictions))
  .on('end', ({ computeUnits }) => console.log('done', computeUnits))
  .on('error', (error) => console.error(error.message))

run.stop()
```

- EyePop opens the address, so it must be reachable from the internet. It can start with `rtsp`, `rtsps`, `rtmp`, `rtmps`, `http` or `https`. A link to a photo or a video works the same way.
- A run finishes with one `end` or one `error`, never both. `stop()` gives `end`. `end` has the `computeUnits` of the whole run, or those known so far when you stop it.
- An `error` that nobody listens for is thrown.
- When the connection to EyePop drops, a livestream reconnects and carries on. It gives an `error` after `timeoutMs` without a connection. A video that had started gives an `error` at once, because it would play from the beginning again.

## Many runs on one connection

`connect` gives you a pipeline to keep. It takes the same settings as `run`:

```ts
const pipeline = eyepop.connect('eyepop.person:latest')

const { predictions } = await pipeline.run(photo)
pipeline.run('rtsp://front-door').on('result', ({ predictions }) => console.log(predictions))

pipeline.close()
```

It plays one livestream at a time: stop one before you run the next, or connect a pipeline for each. `close()` ends what is still running.

## What you get back

- `source`: the photo or address you passed in.
- `predictions`: every prediction. A Pop can give several for one photo. A livestream gives a result for each one. `objects` is always a list, and is empty when nothing is found.
- `computeUnits`: the compute units used, 0 when none were. On a livestream it is the total so far.

## In a browser

Pass a JWT, never an API key. `file` is a `File` from a file input:

```ts
await eyepop.run('eyepop.person:latest', file, { jwt })
```

## Settings

The optional last argument changes any of these for one run or pipeline. What you leave out comes from the environment, then from the default.

| Setting                           | Environment variable  | Default                               |
| --------------------------------- | --------------------- | ------------------------------------- |
| `apiKey`                          | `EYEPOP_API_KEY`      |                                       |
| `jwt`, used instead of an API key |                       |                                       |
| `accountUuid`                     | `EYEPOP_ACCOUNT_UUID` | the account of the API key or JWT     |
| `pipelineUrl`                     | `EYEPOP_URL`          | `https://pipeline.eyepop.ai`          |
| `authUrl`                         | `EYEPOP_AUTH_URL`     | the one that belongs to `pipelineUrl` |
| `timeoutMs`, for one request      |                       | 180000                                |

## Errors

Every failure at EyePop or on the network is an `EyePopError`:

```ts
import { EyePopError } from '@eyepop.ai/pipeline'

try {
  await eyepop.run('eyepop.person:latest', photo)
} catch (error) {
  if (error instanceof EyePopError) console.error(error.code, error.message)
}
```

`message` is for people, `code` is for programs, such as `unauthorized` or `ability_unavailable`, and `cause` is what the server or `fetch` said.
