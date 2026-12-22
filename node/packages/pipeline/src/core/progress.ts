import type { Command } from '../protocol'
import { encode } from './frames'
import type { Output } from './output'
import type { State } from './state'

/** The state a step has reached and what it asked for so far. */
export interface Progress {
  readonly state: State
  readonly outputs: readonly Output[]
}

export function emit(progress: Progress, output: Output): Progress {
  return { state: progress.state, outputs: [...progress.outputs, output] }
}

export function send(progress: Progress, command: Command): Progress {
  return emit(progress, { kind: 'send', frame: encode(command) })
}

export function update<K extends keyof State>(progress: Progress, changes: Pick<State, K>): Progress {
  return { state: { ...progress.state, ...changes }, outputs: progress.outputs }
}

export function takeId(progress: Progress): { readonly id: string; readonly progress: Progress } {
  const { nextId } = progress.state
  return { id: String(nextId), progress: update(progress, { nextId: nextId + 1 }) }
}
