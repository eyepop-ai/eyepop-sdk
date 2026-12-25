import { runList } from './list-run.ts'
import { type Player, type Retries, runMedia } from './media-run.ts'
import { runPhoto } from './photo-run.ts'
import type { PhotoSender } from './photo-sender.ts'
import { type Playable, type PlayablePhoto, playableOf } from './playable.ts'
import { retrying, type Tries } from './retry.ts'
import type { Result, Run } from './types.ts'

export interface Means extends Player {
  upload(photo: Extract<PlayablePhoto, { kind: 'photo' }>, tries: Tries): Promise<Result>
  openSender(): PhotoSender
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
  photo: (photo, { upload }) => runPhoto((tries) => upload(photo, tries)),
  group: (group, { openSender, whenFinished }) => {
    let sender: PhotoSender | undefined
    return runPhoto(
      async (tries) => {
        sender = openSender()
        return sender.send(group, tries)
      },
      () => {
        sender?.close()
        whenFinished()
      },
    )
  },
  video: (video, means) => runMedia(video, untilStarted, means),
  livestream: (livestream, means) => runMedia(livestream, wholeRun, means),
  list: ({ sources }, { openSender, connect, whenFinished }) => {
    let shared: PhotoSender | undefined
    const send: PhotoSender['send'] = async (photo, tries) => {
      shared ??= openSender()
      return shared.send(photo, tries)
    }
    const item: Means = {
      upload: send,
      openSender: () => ({ send, close: () => {} }),
      connect,
      whenFinished: () => {},
    }
    return runList(
      sources,
      (source) => runPlayable(playableOf(source), item),
      () => {
        shared?.close()
        whenFinished()
      },
    )
  },
}

export function runPlayable(playable: Playable, means: Means): Started {
  return (kinds[playable.kind] as Start<Playable>)(playable, means)
}
