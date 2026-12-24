import type { EyePopError } from './error.ts'
import type { Prediction as FramePrediction, Pop, PredictedObject } from './protocol.generated.ts'

/** A photo in memory: a `File`, a `Blob` or its bytes. */
export type Photo = Blob | Uint8Array<ArrayBuffer>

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
  /** What the run cost: 0 when nothing was used, and the total so far on a livestream. */
  computeUnits: number
  /** Only in a list, on a photo that failed. */
  error?: EyePopError
}

/** The events of a run, by name. */
export interface RunEvents {
  /** A `Result`: one for a photo, one per frame for a video or a livestream. */
  result: Result
  /** The run is over, or was stopped. Holds the compute units of the whole run, or so far after `stop()`. */
  end: { computeUnits: number }
  /** The run failed. It ends with either one `end` or one `error`, never both. */
  error: EyePopError
}

/**
 * A run in progress. Listen with `on`, which chains.
 *
 * Without an `error` listener, a failure is thrown.
 */
export interface Run {
  on<Event extends keyof RunEvents>(event: Event, callback: (value: RunEvents[Event]) => void): this
  /** Stops the run. It then gives one `end`, and no more results. */
  stop(): void
}

/** The run of one photo, which can also be awaited for its `Result`. */
export type PhotoRun = Run & Promise<Result>

/** A Pop kept ready on one connection, from `eyepop.connect`. It plays one source at a time. */
export interface Pipeline {
  /** Sends one photo. Await it, or listen for its events. */
  run(photo: Photo): PhotoRun
  /** Plays a video, a livestream or a photo behind an address. Listen for its events. */
  run(media: Media): Run
  /** Ends the run in progress and the connection. The pipeline then refuses new runs. */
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
  /** How long one request may take, and how long a livestream tries to reconnect. 180 seconds by default. */
  timeoutMs?: number
}

/** The SDK. */
export interface EyePop {
  /**
   * Finds what the Pop asks for in one photo.
   *
   * @param pop An ability name, such as `'eyepop.person:latest'`, or a whole Pop.
   * @example const { predictions } = await eyepop.run('eyepop.person:latest', photo)
   */
  run(pop: string | Pop, photo: Photo, config?: Config): PhotoRun
  /**
   * Plays a video, a livestream or a photo behind an address, and closes the connection when it ends.
   *
   * @param pop An ability name, such as `'eyepop.person:latest'`, or a whole Pop.
   * @example eyepop.run('eyepop.person:latest', 'rtsp://front-door').on('result', console.log)
   */
  run(pop: string | Pop, media: Media, config?: Config): Run
  /**
   * Gives back a pipeline that keeps the Pop and its connection for many runs, until `close()`.
   *
   * @param pop An ability name, such as `'eyepop.person:latest'`, or a whole Pop.
   */
  connect(pop: string | Pop, config?: Config): Pipeline
  /** The version of this package. */
  version(): string
}
