import { type Config, type Environment, settingsFrom } from './config.ts'
import type { Pop } from './protocol.ts'
import { signIn } from './sign-in.ts'
import { type Photo, type Prediction, uploadPhoto } from './upload-photo.ts'

export interface Dependencies {
  fetch: typeof globalThis.fetch
  env: Environment
}

export function createRun({ fetch, env }: Dependencies) {
  return async function run(pop: string | Pop, photo: Photo, config: Config = {}): Promise<Prediction> {
    const settings = settingsFrom(config, env)
    const token = await signIn(fetch, settings)
    return uploadPhoto(fetch, settings.pipelineUrl, token, popFrom(pop), photo)
  }
}

function popFrom(pop: string | Pop): Pop {
  return typeof pop === 'string' ? { components: [{ type: 'inference', ability: pop }] } : pop
}
