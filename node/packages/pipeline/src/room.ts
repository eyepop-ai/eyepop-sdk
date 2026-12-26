import { EyePopError } from './error.ts'

export interface Room {
  readonly state: {
    photosOnSocket: number
    readonly waitingForRoom: (() => void)[]
  }
}

export function newRoom(): Room {
  return { state: { photosOnSocket: 0, waitingForRoom: [] } }
}

export async function sendWhenRoom<Value>({ state }: Room, send: () => Promise<Value>): Promise<Value> {
  for (;;) {
    let waitsForRoom = false
    state.photosOnSocket++
    try {
      return await send()
    } catch (error) {
      waitsForRoom = isQueueFull(error) && state.photosOnSocket > 1
      if (!waitsForRoom) throw error
    } finally {
      state.photosOnSocket--
      if (!waitsForRoom) {
        const nextWaiting = state.waitingForRoom.shift()
        nextWaiting?.()
      }
    }
    await new Promise<void>((oneOfOursFinished) => state.waitingForRoom.push(oneOfOursFinished))
  }
}

function isQueueFull(error: unknown): boolean {
  return error instanceof EyePopError && error.code === 'queue_full'
}
