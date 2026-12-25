import { readFile } from 'node:fs/promises'
import { env } from 'node:process'
import { clearInterval, clearTimeout, setInterval, setTimeout } from 'node:timers'
import { createEyePop } from './eyepop.ts'
import type { EyePop } from './types.ts'

const dependencies = {
  fetch,
  WebSocket,
  env,
  now: Date.now,
  random: Math.random,
  timers: { setTimeout, clearTimeout, setInterval, clearInterval },
  readFile,
}

export const eyepop: EyePop = createEyePop(dependencies)

export * from './public-api.ts'
