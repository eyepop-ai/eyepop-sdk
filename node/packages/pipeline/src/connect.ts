import { newTokenStore, type TokenStore } from './clients/compute-api.ts'
import { newPipelineApi, type PipelineApi, uploadPhoto } from './clients/pipeline-api.ts'
import { type Connection, newConnection } from './connection.ts'
import { type Context, createContext, type Dependencies } from './context.ts'
import { EyePopError } from './error.ts'
import { closePhotoSender, newPhotoSender } from './photo-sender.ts'
import { playableOf } from './playable.ts'
import { popFrom } from './pop.ts'
import type { Pop } from './protocol.generated.ts'
import { failedRun, type Means, runPlayable, type Started } from './run-kinds.ts'
import type { Config, Media, Photo, Pipeline, Result, Run, Source } from './types.ts'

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

function runOn(opened: OpenedPipeline, source: Source | Source[]): Started {
  if (opened.closing.signal.aborted) {
    const refusal = new EyePopError('pipeline_closed')
    return failedRun(source, refusal)
  }
  const playable = playableOf(source)
  const means: Means = {
    upload: (photo, tries) => uploadPhoto(opened.pipelineApi, opened.pop, photo, tries),
    openSender: () => {
      const connection = connectionOf(opened)
      return newPhotoSender(connection)
    },
    closeSender: closePhotoSender,
    connect: () => connectionOf(opened),
    pipelineClosing: opened.closing.signal,
  }
  return runPlayable(playable, means)
}

function connectionOf({ context, tokens, pop }: OpenedPipeline): Connection {
  return newConnection(context, tokens, pop)
}

function closePipeline({ closing }: OpenedPipeline): void {
  const stopped = new EyePopError('stopped')
  closing.abort(stopped)
}
