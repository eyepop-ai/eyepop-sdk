import { type Config, createContext, type Dependencies } from './context.ts'
import { createPipelineApiClient, type Photo, type Prediction } from './pipeline-api-client.ts'
import type { Pop } from './protocol.ts'

export function createRun(dependencies: Dependencies) {
  return async function run(pop: string | Pop, photo: Photo, config: Config = {}): Promise<Prediction> {
    const client = createPipelineApiClient(createContext(config, dependencies))
    return client.uploadPhoto(popFrom(pop), photo)
  }
}

function popFrom(pop: string | Pop): Pop {
  return typeof pop === 'string' ? { components: [{ type: 'inference', ability: pop }] } : pop
}
