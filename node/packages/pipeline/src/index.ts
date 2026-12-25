import { createEyePop } from './eyepop.ts'
import type { EyePop } from './types.ts'

const dependencies = {
  fetch,
  WebSocket,
  env: globalThis.process?.env ?? {},
  now: Date.now,
  random: Math.random,
  timers: globalThis,
}

/** EyePop: find things in photos, videos and livestreams. Start with `eyepop.run` or `eyepop.connect`. */
export const eyepop: EyePop = createEyePop(dependencies)

export * from './public-api.ts'
