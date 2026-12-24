import { createTokenStore } from './clients/compute-api.ts'
import { createPipelines } from './connect.ts'
import { createRun } from './run.ts'
import type { EyePop } from './types.ts'

declare const __VERSION__: string

const dependencies = { fetch, WebSocket, env: globalThis.process?.env ?? {}, now: Date.now, random: Math.random }
const open = createPipelines(dependencies, createTokenStore())

/** EyePop: find things in photos, videos and livestreams. Start with `eyepop.run` or `eyepop.connect`. */
export const eyepop: EyePop = {
  run: createRun(open),
  connect: (pop, config) => open(pop, config),
  version: () => __VERSION__,
}

export { type ErrorCode, EyePopError } from './error.ts'
export type { Pop, PredictedObject } from './protocol.generated.ts'
export type * from './types.ts'
