import type { EyePopError } from './error.ts'
import type { EndMessage, Prediction as FramePrediction, Pop, PredictedObject } from './protocol.generated.ts'

/** A photo in memory: a `File`, a `Blob` or its bytes. */
export type Photo = Blob | Uint8Array

/**
 * The address of a video, a livestream or a photo, such as `'rtsp://front-door'` or `'https://example.com/clip.mp4'`.
 * The server works out what it is.
 */
export type Media = string

/** What a run was given. */
export type Source = Photo | Media

/** What the Pop found in one frame. */
export interface Prediction extends Omit<FramePrediction, 'objects'> {
  /** Every object found. Empty when nothing was found. */
  objects: PredictedObject[]
}

/** One answer of a run, in the same shape for every source. */
export interface Result {
  /** The photo or the address that was passed in. */
  source: Source
  predictions: Prediction[]
  /**
   * The compute units used. For an address, the total EyePop has reported so far, which can lag behind: the first
   * results may show 0, and `end` gives the total EyePop reported for the run.
   */
  computeUnits: number
}

/** What a run waits for. */
export interface Status {
  /**
   * `retrying`: a try failed at EyePop's end, and the SDK tries again in `retryInMs`. Every other state comes from
   * EyePop, such as `queued`, `scaling`, `warming` or `processing` while an ability waits for its model.
   */
  state: 'retrying' | 'queued' | 'scaling' | 'warming' | 'processing' | (string & {})
  /** EyePop's words for the state, when it sent some. */
  message?: string
  /** The ability that waits, when one does. */
  ability?: string
  /** For `retrying`: why the last try failed. */
  error?: EyePopError
  /** For `retrying`: how long the SDK waits before the next try. */
  retryInMs?: number
}

/** The events of a run, by name. */
export interface RunEvents {
  /**
   * A `Result`: one for a photo, and one for each prediction EyePop sends for an address, usually one per frame the
   * Pop looks at. A livestream that is read too slowly misses some.
   */
  result: Result
  /**
   * The run is over, or was stopped. Holds the compute units EyePop reported for the run, or so far after `stop()`. A
   * dropped connection can leave out its last few seconds. `reason` is `eos` when the run reached its end.
   */
  end: { computeUnits: number; reason: Exclude<EndMessage['reason'], 'error'> }
  /** The run failed. It ends with either one `end` or one `error`, never both. */
  error: EyePopError
  /** What the run waits for, so an app can show it. It never ends the run. */
  status: Status
}

/**
 * A run in progress. Listen with `on`, which chains.
 *
 * Without an `error` listener, a failure is thrown.
 */
export interface Run {
  on<Event extends keyof RunEvents>(event: Event, callback: (value: RunEvents[Event]) => void): this
  /** Stops the run. It then gives one `end`, and no more results. An awaited photo run throws `stopped`. */
  stop(): void
}

/**
 * A Pop kept for many runs, from `eyepop.connect`. Each photo is its own request. Addresses play on one connection,
 * one at a time. EyePop closes that connection after a minute without work, and the next run opens a new one.
 */
export interface Pipeline {
  /** Sends one photo. Await it, or listen for its events. */
  run(photo: Photo): Run & Promise<Result>
  /** Plays a video, a livestream or a photo behind an address. Listen for its events. */
  run(media: Media): Run
  /** Runs a photo or an address that is only known as a `Source`, such as `result.source`. A photo's run can be awaited. */
  run(source: Source): Run | (Run & Promise<Result>)
  /** Ends every run in progress and the connection. The pipeline then refuses new runs. */
  close(): void
}

/** Settings for one run or pipeline. Whatever is left out comes from the environment, then from the defaults. */
export interface Config {
  /** Defaults to `EYEPOP_API_KEY`. */
  apiKey?: string
  /** Any EyePop JWT, such as a login's. Used instead of the API key. */
  jwt?: string
  /** The account to use, when the key can use several. Defaults to `EYEPOP_ACCOUNT_UUID`. */
  accountUuid?: string
  /** Defaults to `EYEPOP_URL`, then to production. */
  pipelineUrl?: string
  /** Defaults to `EYEPOP_AUTH_URL`, then to the one that matches `pipelineUrl`. */
  authUrl?: string
  /**
   * How long the SDK keeps trying a photo or a video before it gives the last error. 15 minutes by default.
   * A livestream keeps trying until it is stopped. One try takes at most 3 minutes, or `timeoutMs` if that is shorter.
   */
  timeoutMs?: number
}

/** The SDK. */
export interface EyePop {
  /**
   * Finds what the Pop asks for in one photo.
   *
   * @param pop An ability name, such as `'eyepop.person:latest'`, or a whole Pop.
   * @example const result = await eyepop.run('eyepop.person:latest', photo)
   */
  run(pop: string | Pop, photo: Photo, config?: Config): Run & Promise<Result>
  /**
   * Plays a video, a livestream or a photo behind an address, and closes the connection when it ends.
   *
   * @param pop An ability name, such as `'eyepop.person:latest'`, or a whole Pop.
   * @example eyepop.run('eyepop.person:latest', 'rtsp://front-door').on('result', console.log)
   */
  run(pop: string | Pop, media: Media, config?: Config): Run
  /**
   * Runs a photo or an address that is only known as a `Source`, such as `result.source`. A photo's run can be awaited.
   *
   * @param pop An ability name, such as `'eyepop.person:latest'`, or a whole Pop.
   */
  run(pop: string | Pop, source: Source, config?: Config): Run | (Run & Promise<Result>)
  /**
   * Gives back a pipeline that keeps the Pop for many runs, until `close()`.
   *
   * @param pop An ability name, such as `'eyepop.person:latest'`, or a whole Pop.
   */
  connect(pop: string | Pop, config?: Config): Pipeline
  /** The version of this package. */
  version(): string
}
