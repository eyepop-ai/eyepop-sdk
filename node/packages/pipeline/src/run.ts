import { type ComputeApi, createComputeApi } from './clients/compute-api.ts'
import { createPipelineApi, type Photo, type Result } from './clients/pipeline-api.ts'
import { type Config, type Context, createContext, type Dependencies } from './context.ts'
import type { Pop } from './protocol.ts'

export function createRun(dependencies: Dependencies) {
  let latest: { context: Context; computeApi: ComputeApi } | undefined

  function computeApiFor(context: Context): ComputeApi {
    if (!latest || !usesSameToken(latest.context, context)) {
      latest = { context, computeApi: createComputeApi() }
    }
    return latest.computeApi
  }

  return async function run(pop: string | Pop, photo: Photo, config: Config = {}): Promise<Result> {
    const context = createContext(config, dependencies)
    return createPipelineApi(context, computeApiFor(context)).uploadPhoto(popFrom(pop), photo)
  }
}

function usesSameToken(one: Context, other: Context): boolean {
  return one.credential === other.credential && one.accountUuid === other.accountUuid && one.authUrl === other.authUrl
}

function popFrom(pop: string | Pop): Pop {
  return typeof pop === 'string' ? { components: [{ type: 'inference', ability: pop }] } : pop
}
