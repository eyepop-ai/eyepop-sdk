# EyePop for TypeScript

Find things in photos, from Node 24 or later. Not released yet.

```ts
import { readFile } from 'node:fs/promises'
import { eyepop } from '@eyepop.ai/pipeline'

const { objects } = await eyepop.run('eyepop.person:latest', await readFile('photo.jpg'))
```

Set `EYEPOP_API_KEY` first. In a browser, pass the signed-in EyePop user's login token instead:

```ts
await eyepop.run('eyepop.person:latest', input.files[0], { jwt })
```

A failure throws an `EyePopError`, with a `code` such as `ability_unavailable`.
