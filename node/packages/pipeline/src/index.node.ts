import { readFile } from 'node:fs/promises'
import { createEyePop } from './eyepop.ts'
import type { EyePop } from './types.ts'

const dependencies = {
  fetch,
  WebSocket,
  env: globalThis.process?.env ?? {},
  now: Date.now,
  random: Math.random,
  timers: globalThis,
  readFile,
}

export const eyepop: EyePop = createEyePop(dependencies)

export * from './public-api.ts'
