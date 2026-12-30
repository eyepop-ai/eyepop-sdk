import { type ErrorCode, EyePopError } from './error.ts'
import type { Player } from './media-run.ts'
import { sumOfReported } from './playback.ts'
import type { Played, Report } from './run-stream.ts'
import type { Result, Run, Source } from './types.ts'

export type OnFailure = NonNullable<Player['onFailure']>
type StartItem = (source: Source, onFailure: OnFailure) => Run

interface ListRun {
  readonly start: StartItem
  readonly report: Report
  readonly itemsStop: AbortSignal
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

export async function playList(
  sources: Source[],
  start: StartItem,
  report: Report,
  stop: AbortSignal,
): Promise<Played<Result[]>> {
  const listOver = new AbortController()
  const itemsStop = AbortSignal.any([stop, listOver.signal])
  const listRun: ListRun = { start, report, itemsStop }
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

function outcomeOf({ start, report, itemsStop }: ListRun, source: Source): Promise<Outcome> {
  return new Promise((resolve, reject) => {
    let latest: Result | undefined
    let mediaId: string | undefined
    let droppedBeforeFailure: number | undefined
    const item = start(source, ({ droppedFrames }) => {
      droppedBeforeFailure = droppedFrames
    })
    itemsStop.addEventListener('abort', () => item.stop(), { once: true })
    item
      .on('status', (status) => {
        mediaId = status.mediaId ?? mediaId
        report('status', status)
      })
      .on('result', (result) => {
        latest = result
        report('result', result)
      })
      .on('end', ({ computeUnits, reason, droppedFrames }) => {
        if (reason === 'preempted' && !latest) {
          const preemptedBeforeAnyResult = new EyePopError('stopped')
          fail(preemptedBeforeAnyResult, computeUnits, droppedFrames)
        } else resolve({ result: latest, computeUnits, droppedFrames })
      })
      .on('error', (error) => {
        if (codesThatFailEveryItem.includes(error.code)) return reject(error)
        fail(error, latest?.computeUnits ?? 0, droppedBeforeFailure)
      })

    function fail(error: EyePopError, computeUnits: number, droppedFrames?: number) {
      const failed: Result = { source, predictions: [], computeUnits, error, ...(mediaId && { mediaId }) }
      report('result', failed)
      resolve({ result: failed, computeUnits, droppedFrames })
    }
  })
}
