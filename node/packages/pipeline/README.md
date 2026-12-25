# EyePop for TypeScript

Find things in photos, videos and livestreams, from a browser or Node 24 or later. Not released yet.

Set `EYEPOP_API_KEY`, then:

```ts
import { readFile } from 'node:fs/promises'
import { eyepop } from '@eyepop.ai/pipeline'

const result = await eyepop.run('eyepop.person:latest', await readFile('photo.jpg'))
```

Every run gives you a `result` like this one, for a photo, a video or a livestream:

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

- `predictions` holds what the Pop found: several for a photo when the Pop asks for them, one per result for a video or a livestream. `objects` is always a list, and is empty when nothing is found.
- `computeUnits` is what was used, 0 when nothing was. For a video or a livestream it is the total reported so far, which can lag behind, and `end` gives the total EyePop reported for the run.

## The Pop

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

An ability name without a tag gets `:latest`, so `eyepop.person` runs `eyepop.person:latest`. In a whole Pop, write the tag yourself.

A name is always read as `ability`. To use an ability by its UUID, write a whole Pop with `abilityUuid` instead:

```ts
const pop: Pop = { components: [{ type: 'inference', abilityUuid: '<the ability UUID>' }] }
```

The second is what to look at. A photo is a `File`, a `Blob` or its bytes. A video is a path or an address, or `{ media: file }` for a `File` or a `Blob`.

## Options and groups

To set something on a source, pass an object: `file` for a photo, `media` for a video, a path or an address. The options go to EyePop unchanged:

```ts
const roi = { type: 'rectangle' as const, x: 0, y: 0, width: 640, height: 480 }

await eyepop.run('eyepop.person:latest', { file: photo, roi })
eyepop.run('eyepop.person:latest', { media: 'rtsp://front-door', fps: '5/1' }).on('result', console.log)
```

A single photo takes `params`, `roi`, `camera`, `outputs` and `events`, and EyePop refuses the others. `live: true` plays an address as a livestream, such as HLS over `https`.

A `group` is several images looked at together, with one `result`. Each is a `File`, a `Blob`, bytes, a path or an address:

```ts
const result = await eyepop.run('eyepop.person:latest', { group: [front, back, 'https://example.com/side.jpg'] })
```

The images you pass in memory or by path can be up to 32 MiB together.

## Video files

In Node, pass the path of the file, and listen for each `result`. It is read into memory, then uploaded while it plays:

```ts
eyepop.run('eyepop.person:latest', 'clip.mp4').on('result', console.log)
```

A string with no scheme in front, such as `https:` or `rtsp:`, is a path, read from the working directory. `file://` is taken off first. The type comes from the extension of an image or a common video, and is `video/*` for any other. A path to a photo works the same way. A browser cannot read a path, and gives an `EyePopError`.

A `File` or a `Blob` goes as `media`:

```ts
eyepop.run('eyepop.person:latest', { media: file }).on('result', console.log)
```

Its `type` is sent with it. Without one, it is sent as `video/*`.

## Livestreams

Pass an address, and listen for each `result`:

```ts
const run = eyepop
  .run('eyepop.person:latest', 'rtsp://front-door')
  .on('result', (result) => console.log(result.predictions))
  .on('end', (total) => console.log(total.computeUnits))
  .on('error', (error) => console.error(error.message))

run.stop()
```

A photo or a group has the same events, and you can also `await` it, because it has one result. So can a list of them: see [Lists](#lists).

- EyePop opens the address, so it must be reachable from the internet. It can start with `rtsp`, `rtsps`, `rtmp`, `rtmps`, `http` or `https`. A link to a photo or a video works the same way.
- An `rtsp`, `rtsps`, `rtmp` or `rtmps` address plays as a livestream. An `http` or `https` address plays as a video, even a livestream such as HLS, so it does not reconnect, unless you pass `live: true`.
- A run finishes with one `end` or one `error`, never both. `stop()` gives `end`. `total.reason` is `eos`, `stopped` or `preempted`. `total.computeUnits` is what EyePop reported for the run, or so far when you stop it. The `computeUnits` of each result can lag behind it.
- An `error` that nobody listens for is thrown.
- `status` tells you what the run waits for, so you can show it. `state` is `retrying` before the SDK tries again, with the `error` and `retryInMs`. For `media`, a list or a group, EyePop can also report what it waits for, such as `warming` while a model starts, with its own `message` and the `ability`. EyePop's warnings, such as an output that drops events, come as `state` `warning` with its `message` and `info`. A livestream read too slowly gives `dropped`, with the `count` of predictions EyePop left out. A `status` never ends the run.
- When the connection to EyePop drops, a livestream reconnects and carries on. It keeps trying until you stop it. A video that had started gives an `error` at once, because it would play from the beginning again.

## Lists

Pass a list to run many photos or groups in one run. `await` gives a `result` for each, in the same order:

```ts
const results = await eyepop.run('eyepop.person:latest', photos)

for (const result of results) console.log(result.source, result.error ?? result.predictions)
```

A photo that fails gives a `result` with its `error`, and the others carry on. The run as a whole fails only when nothing in the list could work, such as with a refused API key. After `stop()`, an awaited list throws `stopped`.

A list can also hold addresses, such as several cameras. That run cannot be awaited, so listen for its events. `stop()` stops everything, and `end` comes when every item has ended.

## A pipeline to keep

`connect` gives you a pipeline to keep. It takes the same settings as `run`:

```ts
const pipeline = eyepop.connect('eyepop.person:latest')

const result = await pipeline.run(photo)
pipeline.run('rtsp://front-door').on('result', (result) => console.log(result.predictions))

pipeline.close()
```

Each single photo is its own request, a single group has a connection of its own, and the photos and groups of a list share one. Each address or video plays on a connection of its own, which closes when its run ends, so you can run many livestreams at once, and each reconnects or fails alone. `close()` ends what is still running.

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
| `timeoutMs`                       |                       | 900000                                |

`timeoutMs` is how long the SDK keeps trying a photo or the start of a video, 15 minutes by default, because a new server can take 10 minutes to come up. One try takes at most 3 minutes, or `timeoutMs` if that is shorter.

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

When EyePop is busy, fails at its end, or the network drops, the SDK tries again for you, after random waits that grow up to 30 seconds. A photo or a video gives you the last error once `timeoutMs` is used up; a livestream keeps trying until you stop it. A refusal of the request itself, such as `unauthorized` or `invalid_pop`, is not tried again, and nor is a video that has started. A photo whose connection drops while EyePop answers can be counted twice.

`message` is for people, `code` is for programs, such as `unauthorized` or `ability_unavailable`, and `cause` is what the server, `fetch` or `readFile` said.
