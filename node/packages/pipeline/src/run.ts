import { type Config, type EnvironmentVariables, resolveConfig } from './config.ts'
import { exchangeCredential } from './exchange.ts'
import type { Pop } from './protocol.ts'
import { type Photo, type Prediction, uploadPhoto } from './upload-photo.ts'

export interface Dependencies {
  fetch: typeof globalThis.fetch
  env: EnvironmentVariables
}

export function createRun({ fetch, env }: Dependencies) {
  return async function run(pop: string | Pop, photo: Photo, config: Config = {}): Promise<Prediction> {
    const resolved = resolveConfig(config, env)
    const token = await exchangeCredential(fetch, resolved)
    return uploadPhoto(fetch, { pipelineUrl: resolved.pipelineUrl, token, pop: popFrom(pop), photo })
  }
}

function popFrom(pop: string | Pop): Pop {
  return typeof pop === 'string' ? { components: [{ type: 'inference', ability: pop }] } : pop
}
