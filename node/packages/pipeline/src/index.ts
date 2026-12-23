import { createConnect } from './connect.ts'
import { createRun } from './run.ts'

declare const __VERSION__: string

const dependencies = { fetch, WebSocket, env: globalThis.process?.env ?? {} }

export const eyepop = {
  run: createRun(dependencies),
  connect: createConnect(dependencies),
  version: (): string => __VERSION__,
}

export type { Media, Photo, Prediction, Result } from './clients/pipeline-api.ts'
export type { Pipeline } from './connect.ts'
export type { Config } from './context.ts'
export { EyePopError } from './error.ts'
export type { PhotoRun } from './photo-run.ts'
export type { Pop, PredictedObject } from './protocol.ts'
export type { Run } from './run-events.ts'
