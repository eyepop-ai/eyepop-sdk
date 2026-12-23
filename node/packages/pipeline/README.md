# EyePop for TypeScript

Find things in photos, from a browser or Node 24 or later. Not released yet.

```ts
import { readFile } from 'node:fs/promises'
import { eyepop } from '@eyepop.ai/pipeline'

const { predictions } = await eyepop.run('eyepop.person:latest', await readFile('photo.jpg'))

for (const { objects } of predictions) console.log(objects)
```

A Pop can give several predictions for one photo, and `predictions` holds them all.

Set `EYEPOP_API_KEY` first. In a browser, pass a JWT instead, never an API key. `file` is a `File` from a file input:

```ts
await eyepop.run('eyepop.person:latest', file, { jwt })
```

The last argument takes any setting you want to change, such as `accountUuid` or `timeoutMs`. What you leave out comes from the environment, then from the defaults.

Every failure at EyePop or on the network is an `EyePopError`. Its `message` is for people, its `code` is for programs, such as `ability_unavailable`, and its `cause` is what the server or `fetch` said.
