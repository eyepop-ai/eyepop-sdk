import { EyePopError } from './error.ts'

export interface Room {
  sendWhenRoom<Value>(send: () => Promise<Value>): Promise<Value>
}

export function createRoom(): Room {
  const waiting: (() => void)[] = []
  let onSocket = 0

  async function sendWhenRoom<Value>(send: () => Promise<Value>): Promise<Value> {
    for (;;) {
      let waits = false
      onSocket++
      try {
        return await send()
      } catch (error) {
        waits = isQueueFull(error) && onSocket > 1
        if (!waits) throw error
      } finally {
        onSocket--
        if (!waits) waiting.shift()?.()
      }
      await new Promise<void>((oneOfOursFinished) => waiting.push(oneOfOursFinished))
    }
  }

  return { sendWhenRoom }
}

function isQueueFull(error: unknown): boolean {
  return error instanceof EyePopError && error.code === 'queue_full'
}
