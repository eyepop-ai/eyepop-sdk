import { type ErrorCode, EyePopError } from './error.ts'
import type { Player } from './media-run.ts'
import { sumOfReported } from './playback.ts'
import type { Played, Report } from './run-stream.ts'
import type { Result, Run, Source } from './types.ts'

export type OnFailure = NonNullable<Player['onFailure']>
type StartItem = (source: Source, onFailure: OnFailure) => Run

export interface ListSoFar {
  readonly state: { anyItemWorked: boolean; failure?: EyePopError }
}

interface ListRun {
  readonly start: StartItem
  readonly report: Report
  readonly itemsStop: AbortSignal
  readonly listSoFar: ListSoFar
}

interface ItemState {
  latest?: Result
  mediaId?: string
  droppedBeforeFailure?: number | undefined
}

interface Outcome {
  result: Result | undefined
  computeUnits: number
  droppedFrames?: number | undefined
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

export function newListSoFar(): ListSoFar {
  return { state: { anyItemWorked: false } }
}

export function noteWorked({ state }: ListSoFar): void {
  state.anyItemWorked = true
}

export function noteFailure({ state }: ListSoFar, error: unknown): void {
  if (state.anyItemWorked && failsEveryItem(error)) state.failure ??= error
}

export function throwIfListFailed({ state }: ListSoFar): void {
  if (state.failure) throw state.failure
}

function failsEveryItem(error: unknown): error is EyePopError {
  return error instanceof EyePopError && codesThatFailEveryItem.includes(error.code)
}

export async function playList(
  sources: Source[],
  start: StartItem,
  report: Report,
  stop: AbortSignal,
  listSoFar: ListSoFar,
): Promise<Played<Result[]>> {
  const listOver = new AbortController()
  const itemsStop = AbortSignal.any([stop, listOver.signal])
  const listRun: ListRun = { start, report, itemsStop, listSoFar }
  try {
    const outcomesComing = sources.map((source) => outcomeOf(listRun, source))
    const outcomes = await Promise.all(outcomesComing)
    const computeUnits = outcomes.reduce((sum, outcome) => sum + outcome.computeUnits, 0)
    const droppedFrames = sumOfReported(...outcomes.map((outcome) => outcome.droppedFrames))
    const results = outcomes.flatMap(({ result }) => result ?? [])
    const reason = stop.aborted ? 'stopped' : 'eos'
    return { end: { computeUnits, reason, ...(droppedFrames !== undefined && { droppedFrames }) }, value: results }
  } finally {
    listOver.abort()
  }
}

function outcomeOf({ start, report, itemsStop, listSoFar }: ListRun, source: Source): Promise<Outcome> {
  return new Promise((resolve, reject) => {
    const state: ItemState = {}
    const item = start(source, ({ droppedFrames }) => {
      state.droppedBeforeFailure = droppedFrames
    })
    itemsStop.addEventListener('abort', () => item.stop(), { once: true })
    item
      .on('status', (status) => {
        if (status.mediaId) state.mediaId = status.mediaId
        report('status', status)
      })
      .on('result', (result) => {
        state.latest = result
        noteWorked(listSoFar)
        report('result', result)
      })
      .on('end', ({ computeUnits, reason, droppedFrames }) => {
        if (reason === 'preempted' && !state.latest) {
          const preemptedBeforeAnyResult = new EyePopError('stopped')
          fail(preemptedBeforeAnyResult, computeUnits, droppedFrames)
        } else resolve({ result: state.latest, computeUnits, droppedFrames })
      })
      .on('error', (error) => {
        if (failsEveryItem(error) && !listSoFar.state.anyItemWorked) return reject(error)
        noteFailure(listSoFar, error)
        fail(error, state.latest?.computeUnits ?? 0, state.droppedBeforeFailure)
      })

    function fail(error: EyePopError, computeUnits: number, droppedFrames?: number) {
      const { mediaId } = state
      const failed: Result = { source, predictions: [], computeUnits, error, ...(mediaId && { mediaId }) }
      report('result', failed)
      resolve({ result: failed, computeUnits, droppedFrames })
    }
  })
}
