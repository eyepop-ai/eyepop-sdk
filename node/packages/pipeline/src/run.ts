import { type ComputeApi, createComputeApi } from './clients/compute-api.ts'
import { createPipelineApi } from './clients/pipeline-api.ts'
import { type Context, createContext, type Dependencies } from './context.ts'
import { playableOf } from './playable.ts'
import { popFrom } from './pop.ts'
import type { Pop } from './protocol.generated.ts'
import { runPlayable } from './run-kinds.ts'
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

  function run(pop: string | Pop, photo: Photo, config?: Config): Run & Promise<Result>
  function run(pop: string | Pop, media: Media, config?: Config): Run
  function run(pop: string | Pop, source: Source, config?: Config): Run | (Run & Promise<Result>)
  function run(pop: string | Pop, source: Source, config: Config = {}): Run | (Run & Promise<Result>) {
    const wanted = popFrom(pop)
    let connection: Connection | undefined
    return runPlayable(playableOf(source), {
      async upload(photo, tries) {
        const context = createContext(config, dependencies)
        return createPipelineApi(context, computeApiFor(context)).uploadPhoto(wanted, photo, tries)
      },
      connect() {
        const context = createContext(config, dependencies)
        connection = createConnection(context, computeApiFor(context), wanted)
        return connection
      },
      whenFinished: () => connection?.close(),
    })
  }

  return run
}

function usesSameToken(one: Context, other: Context): boolean {
  return one.credential === other.credential && one.accountUuid === other.accountUuid && one.authUrl === other.authUrl
}
