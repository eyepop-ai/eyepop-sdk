# EyePop for TypeScript

Find things in photos, from a browser or Node 24 or later. Not released yet.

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

The second is the photo: a `File`, a `Blob` or its bytes.

## What you get back

- `source`: the photo you passed in.
- `predictions`: every prediction. A Pop can give several for one photo. `objects` is always a list, and is empty when nothing is found.
- `computeUnits`: the compute units used, 0 when none were.

## In a browser

Pass a JWT, never an API key. `file` is a `File` from a file input:

```ts
await eyepop.run('eyepop.person:latest', file, { jwt })
```

## Settings

The optional last argument changes any of these for one run. What you leave out comes from the environment, then from the default.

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
