import { withToken } from './clients/compute-api.ts'
import type { Client } from './connect.ts'
import { paths } from './constants.ts'
import { type Context, createContext } from './context.ts'
import { EyePopError } from './error.ts'
import { answerOf, get, refusalOf, throwLost } from './http.ts'
import type { DatasetStatus } from './protocol.generated.ts'
import { retrying, type Tries, within } from './retry.ts'
import type { Config, Recording } from './types.ts'

interface OpenedRecording {
  readonly client: Client
  readonly mediaId: string
  readonly config: Config
}

type Query = Record<string, string | number | undefined>

interface Read<Answer> {
  readonly route: 'range' | 'frame' | 'clip' | 'dataset'
  readonly query?: Query
  readonly answerIn: (response: Response) => Promise<Answer>
}

type FrameOptions = NonNullable<Parameters<Recording['frame']>[1]>
type Frame = Awaited<ReturnType<Recording['frame']>>
type Clip = Awaited<ReturnType<Recording['clip']>>

export function openRecording(client: Client, mediaId: string, config: Config = {}): Recording {
  const opened: OpenedRecording = { client, mediaId, config }
  return {
    range: () => read(opened, { route: 'range', answerIn: rangeIn }),
    frame: async (timestamp, options) =>
      read(opened, { route: 'frame', query: frameQuery(timestamp, options), answerIn: frameIn }),
    clip: (start, end) => read(opened, { route: 'clip', query: { start, end }, answerIn: clipIn }),
    datasetStatus: () => read(opened, { route: 'dataset', answerIn: datasetStatusIn }),
  }
}

async function read<Answer>({ client, mediaId, config }: OpenedRecording, wanted: Read<Answer>): Promise<Answer> {
  const context = createContext(config, client.dependencies)
  const url = new URL(`${paths.media}/${encodeURIComponent(mediaId)}/${wanted.route}`, context.pipelineUrl)
  for (const [name, value] of Object.entries(wanted.query ?? {})) {
    if (value !== undefined) url.searchParams.set(name, String(value))
  }
  const neverStopped: Tries = { stop: new AbortController().signal, onRetry: () => {}, onStatus: () => {} }
  return retrying(() => readOnce(client, context, url, wanted), context, neverStopped)
}

async function readOnce<Answer>(
  { tokens }: Client,
  context: Context,
  url: URL,
  { answerIn }: Read<Answer>,
): Promise<Answer> {
  const givingUp = new AbortController()
  const answered = async () => {
    const response = await withToken(tokens, context, (token) => get(context, url, token, givingUp.signal))
    if (!response.ok) throw await refusalOf(response, 'reason')
    return answerIn(response)
  }
  try {
    return await within(context, answered())
  } catch (error) {
    givingUp.abort()
    throw error
  }
}

function frameQuery(timestamp: number, { box, maxWidth, maxHeight }: FrameOptions = {}): Query {
  return { timestamp, bbox: box && wholePixelsAround(box), maxWidth, maxHeight }
}

function wholePixelsAround({ x, y, width, height }: NonNullable<FrameOptions['box']>): string {
  if (x === undefined || y === undefined || width === undefined || height === undefined) {
    throw new EyePopError('invalid_request', 'A box needs its x, y, width and height.')
  }
  const left = Math.floor(x)
  const top = Math.floor(y)
  const right = Math.ceil(x + width)
  const bottom = Math.ceil(y + height)
  return [left, top, right - left, bottom - top].join()
}

async function rangeIn(response: Response): Promise<{ start: number; end: number }> {
  const { start_ns: start, end_ns: end } = await answerOf<{ start_ns: number; end_ns: number }>(response)
  if (typeof start !== 'number' || typeof end !== 'number') throw new EyePopError('unexpected_answer')
  return { start, end }
}

async function frameIn(response: Response): Promise<Frame> {
  const image = await response.blob().catch(throwLost)
  return { image, computeUnits: computeUnitsOf(response) }
}

async function clipIn(response: Response): Promise<Clip> {
  const start = Number.parseInt(response.headers.get('X-Start-Ns') ?? '', 10)
  const end = Number.parseInt(response.headers.get('X-End-Ns') ?? '', 10)
  if (!response.body || Number.isNaN(start) || Number.isNaN(end)) throw new EyePopError('unexpected_answer')
  return { video: response.body, start, end, computeUnits: computeUnitsOf(response) }
}

async function datasetStatusIn(response: Response): Promise<DatasetStatus> {
  const status = await answerOf<DatasetStatus>(response)
  if (!status.chunks) throw new EyePopError('unexpected_answer')
  return status as DatasetStatus
}

function computeUnitsOf({ headers }: Response): number {
  return Number(headers.get('X-Milli-Compute-Units')) / 1000
}
