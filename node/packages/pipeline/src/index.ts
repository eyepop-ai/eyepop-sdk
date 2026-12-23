import { createRun } from './run.ts'

declare const __VERSION__: string

export const eyepop = {
  run: createRun({ fetch, env: globalThis.process?.env ?? {} }),
  version: (): string => __VERSION__,
}

export type { Photo, PhotoResult, Prediction } from './clients/pipeline-api.ts'
export type { Config } from './context.ts'
export { EyePopError } from './error.ts'
export type { Pop, PredictedObject } from './protocol.ts'
