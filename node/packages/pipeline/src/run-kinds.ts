import { runList } from './list-run.ts'
import { type Player, type Retries, runMedia } from './media-run.ts'
import { runPhoto } from './photo-run.ts'
import { createPhotoSender, type PhotoSender } from './photo-sender.ts'
import { type Playable, playableOf } from './playable.ts'
import { retrying, type Tries } from './retry.ts'
import type { Photo, Result, Run } from './types.ts'

export interface Means extends Player {
  upload(photo: Photo, tries: Tries): Promise<Result>
}

export type Started = Run | (Run & Promise<Result>) | (Run & Promise<Result[]>)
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
  list: ({ sources }, { connect, whenFinished }) => {
    let sender: PhotoSender | undefined
    const upload: Means['upload'] = async (photo, tries) => {
      sender ??= createPhotoSender(connect())
      return sender.send(photo, tries)
    }
    const item: Means = { upload, connect, whenFinished: () => {} }
    return runList(
      sources,
      (source) => runPlayable(playableOf(source), item),
      () => {
        sender?.close()
        whenFinished()
      },
    )
  },
}

export function runPlayable(playable: Playable, means: Means): Started {
  return (kinds[playable.kind] as Start<Playable>)(playable, means)
}
