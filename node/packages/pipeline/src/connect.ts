import { newTokenStore, type TokenStore } from './clients/compute-api.ts'
import { newPipelineApi, type PipelineApi, uploadPhoto } from './clients/pipeline-api.ts'
import { type Connection, newConnection } from './connection.ts'
import { type Context, createContext, type Dependencies } from './context.ts'
import { EyePopError } from './error.ts'
import { playList } from './list-run.ts'
import { type PlayableMedia, playMedia } from './media-run.ts'
import { playPhoto } from './photo-run.ts'
import { closePhotoSender, newPhotoSender, type PhotoSender, type PhotoTries, sendPhoto } from './photo-sender.ts'
import { type PlayableOverSocket, playableOf } from './playable.ts'
import { popFrom } from './pop.ts'
import type { Pop } from './protocol.generated.ts'
import { type Play, type Report, startAwaitableRun, startRun } from './run-stream.ts'
import type { Config, Media, Photo, Pipeline, Result, Run, Source } from './types.ts'

export type Started = Run | (Run & Promise<Result>) | (Run & Promise<Result[]>)

export interface Client {
  readonly dependencies: Dependencies
  readonly tokens: TokenStore
}

interface OpenedPipeline {
  readonly context: Context
  readonly tokens: TokenStore
  readonly pipelineApi: PipelineApi
  readonly pop: Pop
  readonly closing: AbortController
}

export function newClient(dependencies: Dependencies): Client {
  const tokens = newTokenStore()
  return { dependencies, tokens }
}

export function openPipeline({ dependencies, tokens }: Client, pop: string | Pop, config: Config = {}): Pipeline {
  const context = createContext(config, dependencies)
  const pipelineApi = newPipelineApi(context, tokens)
  const wholePop = popFrom(pop)
  const opened: OpenedPipeline = {
    context,
    tokens,
    pipelineApi,
    pop: wholePop,
    closing: new AbortController(),
  }

  function run(photo: Photo): Run & Promise<Result>
  function run(photos: Photo[]): Run & Promise<Result[]>
  function run(media: Media): Run
  function run(sources: Source[]): Run
  function run(source: Source): Run | (Run & Promise<Result>)
  function run(source: Source | Source[]): Started {
    return runOn(opened, source)
  }
  const close = () => closePipeline(opened)

  return { run, close }
}

export function failedRun(source: Source | Source[], error: unknown): Started {
  const fail = () => {
    throw error
  }
  if (Array.isArray(source)) {
    const playFailedList: Play<Result[]> = (report, stop) => playList(source, fail, report, stop)
    return startList(source, playFailedList)
  }
  const playable = playableOf(source)
  const failToStart = async (): Promise<never> => fail()
  if (playable.kind === 'video' || playable.kind === 'livestream') return startRun(failToStart)
  return startPhotoRun(failToStart)
}

function runOn(opened: OpenedPipeline, source: Source | Source[]): Started {
  const pipelineClosing = opened.closing.signal
  if (pipelineClosing.aborted) {
    const refusal = new EyePopError('pipeline_closed')
    return failedRun(source, refusal)
  }
  const playable = playableOf(source)
  switch (playable.kind) {
    case 'photo': {
      const { pipelineApi, pop } = opened
      const send = (tries: PhotoTries) => uploadPhoto(pipelineApi, pop, playable, tries)
      return startPhotoRun(send, pipelineClosing)
    }
    case 'asset':
    case 'group': {
      const play: Play<Result> = (report, stop) => playOverOwnSocket(opened, playable, report, stop)
      return startAwaitableRun(play, pipelineClosing)
    }
    case 'video':
    case 'livestream':
      return startMediaRun(opened, playable)
    case 'list': {
      const { sources } = playable
      const play: Play<Result[]> = (report, stop) => playListOverSharedSocket(opened, sources, report, stop)
      return startList(sources, play, pipelineClosing)
    }
  }
}

function startPhotoRun(send: (tries: PhotoTries) => Promise<Result>, pipelineClosing?: AbortSignal) {
  const play: Play<Result> = (report, stop) => playPhoto(send, report, stop)
  return startAwaitableRun(play, pipelineClosing)
}

function startMediaRun(opened: OpenedPipeline, media: PlayableMedia): Run {
  const play: Play<void> = (report, stop) => {
    const connection = connectionOf(opened)
    return playMedia(media, connection, report, stop)
  }
  return startRun(play, opened.closing.signal)
}

function startList(sources: Source[], play: Play<Result[]>, pipelineClosing?: AbortSignal) {
  const canBeAwaited = sources.every((source) => ['photo', 'asset', 'group'].includes(playableOf(source).kind))
  return canBeAwaited ? startAwaitableRun(play, pipelineClosing) : startRun(play, pipelineClosing)
}

async function playOverOwnSocket(opened: OpenedPipeline, photo: PlayableOverSocket, report: Report, stop: AbortSignal) {
  const connection = connectionOf(opened)
  const sender = newPhotoSender(connection)
  const send = (tries: PhotoTries) => sendPhoto(sender, photo, tries)
  try {
    return await playPhoto(send, report, stop)
  } finally {
    closePhotoSender(sender)
  }
}

async function playListOverSharedSocket(opened: OpenedPipeline, sources: Source[], report: Report, stop: AbortSignal) {
  const connection = connectionOf(opened)
  const sharedSender = newPhotoSender(connection)
  const startItem = (source: Source) => startListItem(opened, sharedSender, source)
  try {
    return await playList(sources, startItem, report, stop)
  } finally {
    closePhotoSender(sharedSender)
  }
}

function startListItem(opened: OpenedPipeline, sharedSender: PhotoSender, source: Source): Run {
  const playable = playableOf(source)
  if (playable.kind === 'video' || playable.kind === 'livestream') return startMediaRun(opened, playable)
  const send = (tries: PhotoTries) => sendPhoto(sharedSender, playable, tries)
  return startPhotoRun(send, opened.closing.signal)
}

function connectionOf({ context, tokens, pop }: OpenedPipeline): Connection {
  return newConnection(context, tokens, pop)
}

function closePipeline({ closing }: OpenedPipeline): void {
  const stopped = new EyePopError('stopped')
  closing.abort(stopped)
}
