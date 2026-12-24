import type { EyePopError } from './error.ts'
import type {
  Config,
  Prediction as FramePrediction,
  Pop,
  PredictedObject,
  RunEnd,
  RunResult,
  RunStatus,
} from './protocol.generated.ts'

export type { Config }

// A mapped type, not Omit, so that each field keeps the documentation generated for it.
type WithOwnFieldTypes<Generated, Own> = {
  [Field in keyof Generated]: Field extends keyof Own ? Own[Field] : Generated[Field]
}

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
export interface Result extends WithOwnFieldTypes<RunResult, { source: Source; predictions: Prediction[] }> {}

/** What a run waits for. */
export interface Status
  extends WithOwnFieldTypes<
    RunStatus,
    { state: 'retrying' | 'queued' | 'scaling' | 'warming' | 'processing' | (string & {}); error: EyePopError }
  > {}

/** The events of a run, by name. */
export interface RunEvents {
  /**
   * A `Result`: one for a photo, and one for each prediction EyePop sends for an address, usually one per frame the
   * Pop looks at. A livestream that is read too slowly misses some.
   */
  result: Result
  /** The run is over, or was stopped. */
  end: RunEnd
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
