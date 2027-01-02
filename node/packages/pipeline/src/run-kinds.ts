import { newListSoFar, type OnFailure, playList } from './list-run.ts'
import { type Player, playMedia, type Retries } from './media-run.ts'
import { playPhoto } from './photo-run.ts'
import { type PhotoSender, type PhotoTries, sendPhoto } from './photo-sender.ts'
import { isRecorded, type Playable, type PlayableFile, type PlayablePhoto, playableOf } from './playable.ts'
import { retrying } from './retry.ts'
import { type Play, type Report, startAwaitableRun, startRun } from './run-stream.ts'
import type { Result, Run, Source } from './types.ts'

export interface Means extends Player {
  upload(photo: PlayableFile, tries: PhotoTries): Promise<Result>
  openSender(): PhotoSender
  closeSender(sender: PhotoSender): void
  readonly pipelineClosing: AbortSignal
}

export type Started = Run | (Run & Promise<Result>) | (Run & Promise<Result[]>)
type PlayableMedia = Extract<Playable, { kind: 'video' | 'livestream' }>
type Start<Kind extends Playable> = (playable: Kind, means: Means) => Started
type Kinds = { [Name in Playable['kind']]: Start<Extract<Playable, { kind: Name }>> }

const untilStarted: Retries = async (start, context, tries) => {
  const { ended } = await retrying(start, context, tries)
  return ended
}

const wholeRun: Retries = (start, context, tries) =>
  retrying(async () => (await start()).ended, { ...context, timeoutMs: Infinity }, tries)

async function playOverOwnSocket(
  photo: PlayablePhoto,
  { openSender, closeSender, onFailure }: Means,
  report: Report,
  stop: AbortSignal,
) {
  const sender = openSender()
  const send = (tries: PhotoTries) => sendPhoto(sender, photo, { ...tries, onFailure })
  try {
    return await playPhoto(send, report, stop)
  } finally {
    closeSender(sender)
  }
}

function startPhoto(photo: PlayableFile, means: Means) {
  if (isRecorded(photo)) return startOverOwnSocket(photo, means)
  const { upload, onFailure, pipelineClosing } = means
  const send = (tries: PhotoTries) => upload(photo, { ...tries, onFailure })
  const play: Play<Result> = (report, stop) => playPhoto(send, report, stop)
  return startAwaitableRun(play, pipelineClosing)
}

function startOverOwnSocket(photo: PlayablePhoto, means: Means) {
  const play: Play<Result> = (report, stop) => playOverOwnSocket(photo, means, report, stop)
  return startAwaitableRun(play, means.pipelineClosing)
}

function startMedia(media: PlayableMedia, retries: Retries, player: Player, pipelineClosing: AbortSignal): Run {
  const play: Play<void> = (report, stop) => playMedia(media, retries, player, report, stop)
  return startRun(play, pipelineClosing)
}

function startList(sources: Source[], play: Play<Result[]>, pipelineClosing: AbortSignal) {
  const canBeAwaited = sources.every((source) => ['photo', 'asset', 'group'].includes(playableOf(source).kind))
  return canBeAwaited ? startAwaitableRun(play, pipelineClosing) : startRun(play, pipelineClosing)
}

async function playListOverSharedSocket(sources: Source[], means: Means, report: Report, stop: AbortSignal) {
  const { openSender, closeSender, connect, pipelineClosing } = means
  const sharedSender = openSender()
  const item: Means = {
    upload: (photo, tries) => sendPhoto(sharedSender, photo, tries),
    openSender: () => sharedSender,
    closeSender: () => {},
    connect,
    pipelineClosing,
  }
  const startItem = (source: Source, onFailure: OnFailure) => {
    const playable = playableOf(source)
    return runPlayable(playable, { ...item, onFailure })
  }
  try {
    return await playList(sources, startItem, report, stop, sharedSender.listSoFar)
  } finally {
    closeSender(sharedSender)
  }
}

function startListOverSharedSocket(sources: Source[], means: Means) {
  const play: Play<Result[]> = (report, stop) => playListOverSharedSocket(sources, means, report, stop)
  return startList(sources, play, means.pipelineClosing)
}

const kinds: Kinds = {
  photo: startPhoto,
  asset: startOverOwnSocket,
  group: startOverOwnSocket,
  video: (video, means) => startMedia(video, untilStarted, means, means.pipelineClosing),
  livestream: (livestream, means) => startMedia(livestream, wholeRun, means, means.pipelineClosing),
  list: ({ sources }, means) => startListOverSharedSocket(sources, means),
}

export function runPlayable(playable: Playable, means: Means): Started {
  return (kinds[playable.kind] as Start<Playable>)(playable, means)
}

export function failedRun(source: Source | Source[], error: unknown): Started {
  const fail = () => {
    throw error
  }
  const neverClosing = new AbortController().signal
  if (Array.isArray(source)) {
    const listSoFar = newListSoFar()
    const playFailedList: Play<Result[]> = (report, stop) => playList(source, fail, report, stop, listSoFar)
    return startList(source, playFailedList, neverClosing)
  }
  const playable = playableOf(source)
  if (playable.kind === 'video' || playable.kind === 'livestream') {
    const failingPlayer: Player = { connect: fail }
    return startMedia(playable, untilStarted, failingPlayer, neverClosing)
  }
  const failToSend = async (): Promise<Result> => fail()
  const playFailedPhoto: Play<Result> = (report, stop) => playPhoto(failToSend, report, stop)
  return startAwaitableRun(playFailedPhoto, neverClosing)
}
