import { type Player, type Retries, runMedia } from './media-run.ts'
import { runPhoto } from './photo-run.ts'
import type { Playable } from './playable.ts'
import { retrying, type Tries } from './retry.ts'
import type { Photo, Result, Run } from './types.ts'

export interface Means extends Player {
  upload(photo: Photo, tries: Tries): Promise<Result>
}

type Started = Run | (Run & Promise<Result>)
type Start<Kind extends Playable> = (playable: Kind, means: Means) => Started
type Kinds = { [Name in Playable['kind']]: Start<Extract<Playable, { kind: Name }>> }

const untilStarted: Retries = async (start, context, tries) => {
  const { ended } = await retrying(start, context, tries)
  return ended
}

const wholeRun: Retries = (start, context, tries) =>
  retrying(async () => (await start()).ended, { ...context, timeoutMs: Infinity }, tries)

const kinds: Kinds = {
  photo: ({ photo }, { upload }) => runPhoto((tries) => upload(photo, tries)),
  video: ({ url }, means) => runMedia(url, untilStarted, means),
  livestream: ({ url }, means) => runMedia(url, wholeRun, means),
}

export function runPlayable(playable: Playable, means: Means): Started {
  return (kinds[playable.kind] as Start<Playable>)(playable, means)
}
