# EyePop for TypeScript

Find things in photos, from a browser or Node 24 or later. Not released yet.

```ts
import { readFile } from 'node:fs/promises'
import { eyepop } from '@eyepop.ai/pipeline'

const { objects } = await eyepop.run('eyepop.person:latest', await readFile('photo.jpg'))
```

Set `EYEPOP_API_KEY` first. In a browser, pass the EyePop user's JWT instead. `file` is a `File` from a file input:

```ts
await eyepop.run('eyepop.person:latest', file, { jwt })
```

When EyePop refuses a request, `run` throws an `EyePopError` with a `code`, such as `ability_unavailable`. When the network fails, the code is `connection_failed` and `cause` holds the error from `fetch`.
