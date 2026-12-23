import { createComputeApi } from './clients/compute-api.ts'
import { createPipelineApi, type Photo, type PhotoResult, type PipelineApi } from './clients/pipeline-api.ts'
import { type Config, type Context, createContext, type Dependencies, isSameContext } from './context.ts'
import type { Pop } from './protocol.ts'

export function createRun(dependencies: Dependencies) {
  let latest: { context: Context; pipelineApi: PipelineApi } | undefined

  function pipelineApiFor(context: Context): PipelineApi {
    if (!latest || !isSameContext(latest.context, context)) {
      latest = { context, pipelineApi: createPipelineApi(context, createComputeApi(context)) }
    }
    return latest.pipelineApi
  }

  return async function run(pop: string | Pop, photo: Photo, config: Config = {}): Promise<PhotoResult> {
    return pipelineApiFor(createContext(config, dependencies)).uploadPhoto(popFrom(pop), photo)
  }
}

function popFrom(pop: string | Pop): Pop {
  return typeof pop === 'string' ? { components: [{ type: 'inference', ability: pop }] } : pop
}
