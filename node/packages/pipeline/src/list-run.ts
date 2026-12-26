import { type ErrorCode, EyePopError } from './error.ts'
import { playableOf } from './playable.ts'
import { handled, withEvents } from './run-events.ts'
import type { Result, Run, Source } from './types.ts'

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
  const stopping = new AbortController()
  const canBeAwaited = sources.every((source) => ['photo', 'group'].includes(playableOf(source).kind))

  function outcomeOf(source: Source): Promise<Outcome> {
    return new Promise((resolve, reject) => {
      let latest: Result | undefined
      const item = start(source)
      stopping.signal.addEventListener('abort', () => item.stop())
      item
        .on('status', (status) => emit('status', status))
        .on('result', (result) => {
          latest = result
          emit('result', result)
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
        emit('result', failed)
        resolve({ result: failed, computeUnits })
      }
    })
  }

  const { finished, on, emit } = withEvents(async (): Promise<Result[]> => {
    try {
      const outcomes = await Promise.all(sources.map(outcomeOf))
      const computeUnits = outcomes.reduce((sum, outcome) => sum + outcome.computeUnits, 0)
      emit('end', { computeUnits, reason: stopping.signal.aborted ? 'stopped' : 'eos' })
      if (stopping.signal.aborted && canBeAwaited) throw new EyePopError('stopped')
      return outcomes.flatMap(({ result }) => result ?? [])
    } finally {
      stopping.abort()
      whenFinished()
    }
  })

  function stop() {
    if (canBeAwaited) handled(finished)
    stopping.abort()
  }

  return canBeAwaited ? Object.assign(finished, { on, stop }) : { on, stop }
}
