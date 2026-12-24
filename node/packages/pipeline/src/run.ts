import { type ComputeApi, createComputeApi } from './clients/compute-api.ts'
import { createPipelineApi, isMedia } from './clients/pipeline-api.ts'
import { type Context, createContext, type Dependencies } from './context.ts'
import { runMedia } from './media-run.ts'
import { runPhoto } from './photo-run.ts'
import { popFrom } from './pop.ts'
import type { Pop } from './protocol.generated.ts'
import type { Tries } from './retry.ts'
import { type Connection, createConnection } from './socket.ts'
import type { Config, EyePop, Media, Photo, Result, Run, Source } from './types.ts'

export function createRun(dependencies: Dependencies): EyePop['run'] {
  let latest: { context: Context; computeApi: ComputeApi } | undefined

  function computeApiFor(context: Context): ComputeApi {
    if (!latest || !usesSameToken(latest.context, context)) {
      latest = { context, computeApi: createComputeApi() }
    }
    return latest.computeApi
  }

  async function upload(pop: Pop, photo: Photo, config: Config, tries: Tries) {
    const context = createContext(config, dependencies)
    return createPipelineApi(context, computeApiFor(context)).uploadPhoto(pop, photo, tries)
  }

  function runMediaOnce(pop: Pop, media: Media, config: Config): Run {
    let connection: Connection | undefined
    function connect(): Connection {
      const context = createContext(config, dependencies)
      connection = createConnection(context, computeApiFor(context), pop)
      return connection
    }
    return runMedia(media, connect, () => connection?.close())
  }

  function run(pop: string | Pop, photo: Photo, config?: Config): Run & Promise<Result>
  function run(pop: string | Pop, media: Media, config?: Config): Run
  function run(pop: string | Pop, source: Source, config?: Config): Run | (Run & Promise<Result>)
  function run(pop: string | Pop, source: Source, config: Config = {}): Run | (Run & Promise<Result>) {
    if (isMedia(source)) return runMediaOnce(popFrom(pop), source, config)
    return runPhoto((tries) => upload(popFrom(pop), source, config, tries))
  }

  return run
}

function usesSameToken(one: Context, other: Context): boolean {
  return one.credential === other.credential && one.accountUuid === other.accountUuid && one.authUrl === other.authUrl
}
