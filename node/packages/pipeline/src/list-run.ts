import { type ErrorCode, EyePopError } from './error.ts'
import { playableOf } from './playable.ts'
import { emit, handled, type Listeners, listenerFor, newListeners, reported } from './run-events.ts'
import type { Result, Run, Source } from './types.ts'

interface ListRun {
  readonly sources: Source[]
  readonly start: (source: Source) => Run
  readonly whenFinished: () => void
  readonly canBeAwaited: boolean
  readonly listeners: Listeners
  readonly state: { readonly stopping: AbortController }
}

interface Outcome {
  result: Result | undefined
  computeUnits: number
}

const codesThatFailEveryItem: string[] = [
  'missing_api_key',
  'pipeline_closed',
  'unauthorized',
  'forbidden',
  'account_required',
  'origin_not_allowed',
  'invalid_pop',
  'unsupported_pop',
  'ability_unavailable',
] satisfies ErrorCode[]

export function runList(
  sources: Source[],
  start: (source: Source) => Run,
  whenFinished: () => void,
): Run | (Run & Promise<Result[]>) {
  const canBeAwaited = sources.every((source) => ['photo', 'asset', 'group'].includes(playableOf(source).kind))
  const listRun: ListRun = {
    sources,
    start,
    whenFinished,
    canBeAwaited,
    listeners: newListeners(),
    state: { stopping: new AbortController() },
  }
  const listing = listed(listRun)
  const finished = reported(listRun.listeners, listing)
  const on = listenerFor(listRun.listeners, finished)
  const stop = () => stopList(listRun, finished)
  return canBeAwaited ? Object.assign(finished, { on, stop }) : { on, stop }
}

async function listed(listRun: ListRun): Promise<Result[]> {
  const { sources, whenFinished, canBeAwaited, listeners, state } = listRun
  const { stopping } = state
  try {
    const outcomesComing = sources.map((source) => outcomeOf(listRun, source))
    const outcomes = await Promise.all(outcomesComing)
    const computeUnits = outcomes.reduce((sum, outcome) => sum + outcome.computeUnits, 0)
    emit(listeners, 'end', { computeUnits, reason: stopping.signal.aborted ? 'stopped' : 'eos' })
    if (stopping.signal.aborted && canBeAwaited) throw new EyePopError('stopped')
    return outcomes.flatMap(({ result }) => result ?? [])
  } finally {
    stopping.abort()
    whenFinished()
  }
}

function outcomeOf({ start, listeners, state }: ListRun, source: Source): Promise<Outcome> {
  return new Promise((resolve, reject) => {
    let latest: Result | undefined
    const item = start(source)
    state.stopping.signal.addEventListener('abort', () => item.stop())
    item
      .on('status', (status) => emit(listeners, 'status', status))
      .on('result', (result) => {
        latest = result
        emit(listeners, 'result', result)
      })
      .on('end', ({ computeUnits, reason }) => {
        if (reason === 'preempted' && !latest) {
          const preemptedBeforeAnyResult = new EyePopError('stopped')
          fail(preemptedBeforeAnyResult, computeUnits)
        } else resolve({ result: latest, computeUnits })
      })
      .on('error', (error) => {
        if (codesThatFailEveryItem.includes(error.code)) return reject(error)
        fail(error, latest?.computeUnits ?? 0)
      })

    function fail(error: EyePopError, computeUnits: number) {
      const failed: Result = { source, predictions: [], computeUnits, error }
      emit(listeners, 'result', failed)
      resolve({ result: failed, computeUnits })
    }
  })
}

function stopList({ canBeAwaited, state }: ListRun, finished: Promise<Result[]>): void {
  if (canBeAwaited) handled(finished)
  state.stopping.abort()
}
