import { type ErrorCode, EyePopError } from './error.ts'
import type { Player } from './media-run.ts'
import type { PhotoListener } from './photo-sender.ts'
import { sumOfReported } from './playback.ts'
import type { Played, Report } from './run-stream.ts'
import type { Result, Run, Source } from './types.ts'

export type ItemListener = PhotoListener & Required<Pick<Player, 'onFailure'>>
type StartItem = (source: Source, listener: ItemListener) => Run

interface ListRun {
  readonly start: StartItem
  readonly report: Report
  readonly itemsStop: AbortSignal
  readonly listFailure: AbortController
  readonly state: { anyItemWorked: boolean }
}

interface ItemState {
  photoAnswered?: boolean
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

function failsEveryItem(error: unknown): boolean {
  return error instanceof EyePopError && codesThatFailEveryItem.includes(error.code)
}

export async function playList(
  sources: Source[],
  start: StartItem,
  report: Report,
  stop: AbortSignal,
): Promise<Played<Result[]>> {
  const listFailure = new AbortController()
  const listOver = new AbortController()
  const itemsStop = AbortSignal.any([stop, listOver.signal])
  const state = { anyItemWorked: false }
  const listRun: ListRun = { start, report, itemsStop, listFailure, state }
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

function outcomeOf(listRun: ListRun, source: Source): Promise<Outcome> {
  const { start, report, itemsStop, listFailure } = listRun
  return new Promise((resolve, reject) => {
    const state: ItemState = {}
    const item = start(source, {
      onFailure: ({ droppedFrames }) => {
        state.droppedBeforeFailure = droppedFrames
      },
      onPhotoAnswered: () => {
        state.photoAnswered = true
        listRun.state.anyItemWorked = true
      },
      onTryFailed: (error) => {
        if (listRun.state.anyItemWorked && failsEveryItem(error)) listFailure.abort(error)
      },
    })
    itemsStop.addEventListener('abort', () => item.stop(), { once: true })
    const stopUnlessAnswered = () => {
      if (!state.photoAnswered) item.stop()
    }
    listFailure.signal.addEventListener('abort', stopUnlessAnswered, { once: true })
    item
      .on('status', (status) => {
        if (status.mediaId) state.mediaId = status.mediaId
        report('status', status)
      })
      .on('result', (result) => {
        state.latest = result
        listRun.state.anyItemWorked = true
        report('result', result)
      })
      .on('end', ({ computeUnits, reason, droppedFrames }) => {
        if (reason === 'stopped' && listFailure.signal.aborted) {
          fail(listFailure.signal.reason, computeUnits, droppedFrames)
        } else if (reason === 'preempted' && !state.latest) {
          const preemptedBeforeAnyResult = new EyePopError('stopped')
          fail(preemptedBeforeAnyResult, computeUnits, droppedFrames)
        } else resolve({ result: state.latest, computeUnits, droppedFrames })
      })
      .on('error', (error) => {
        const endsTheList = failsEveryItem(error)
        if (endsTheList && !listRun.state.anyItemWorked) return reject(error)
        if (endsTheList) listFailure.abort(error)
        const itemError = endsTheList ? listFailure.signal.reason : error
        fail(itemError, state.latest?.computeUnits ?? 0, state.droppedBeforeFailure)
      })

    function fail(error: EyePopError, computeUnits: number, droppedFrames?: number) {
      const { mediaId } = state
      const failed: Result = { source, predictions: [], computeUnits, error, ...(mediaId && { mediaId }) }
      report('result', failed)
      resolve({ result: failed, computeUnits, droppedFrames })
    }
  })
}
