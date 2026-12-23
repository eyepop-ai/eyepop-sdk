import { type ComputeApi, createComputeApi } from './clients/compute-api.ts'
import { createPipelineApi, isMedia, type Media, type Photo, type Result } from './clients/pipeline-api.ts'
import { type Config, type Context, createContext, type Dependencies } from './context.ts'
import { type Run, runMedia } from './media-run.ts'
import { popFrom } from './pop.ts'
import type { Pop } from './protocol.ts'
import { createConnection } from './socket.ts'

export function createRun(dependencies: Dependencies) {
  let latest: { context: Context; computeApi: ComputeApi } | undefined

  function computeApiFor(context: Context): ComputeApi {
    if (!latest || !usesSameToken(latest.context, context)) {
      latest = { context, computeApi: createComputeApi() }
    }
    return latest.computeApi
  }

  async function runPhoto(pop: Pop, photo: Photo, config: Config): Promise<Result> {
    const context = createContext(config, dependencies)
    return createPipelineApi(context, computeApiFor(context)).uploadPhoto(pop, photo)
  }

  function runMediaOnce(pop: Pop, media: Media, config: Config): Run {
    const context = createContext(config, dependencies)
    const connection = createConnection(context, computeApiFor(context), pop)
    return runMedia(media, connection, context.timeoutMs, connection.close)
  }

  function run(pop: string | Pop, photo: Photo, config?: Config): Promise<Result>
  function run(pop: string | Pop, media: Media, config?: Config): Run
  function run(pop: string | Pop, source: Photo | Media, config: Config = {}): Promise<Result> | Run {
    return isMedia(source) ? runMediaOnce(popFrom(pop), source, config) : runPhoto(popFrom(pop), source, config)
  }

  return run
}

function usesSameToken(one: Context, other: Context): boolean {
  return one.credential === other.credential && one.accountUuid === other.accountUuid && one.authUrl === other.authUrl
}
