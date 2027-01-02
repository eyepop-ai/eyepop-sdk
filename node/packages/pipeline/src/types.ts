import type { EyePopError } from './error.ts'
import type {
  Config,
  DatasetStatus,
  Prediction as FramePrediction,
  Pop,
  PredictedObject,
  RunEnd,
  RunResult,
  RunStatus,
  SetSource,
  StatusState,
} from './protocol.generated.ts'

export type { Config, DatasetStatus, StatusState }

type WithOwnFieldTypes<Generated, Own> = {
  [Field in keyof Generated]: Field extends keyof Own ? Own[Field] : Generated[Field]
}

/** What can be set on a source, such as `roi` or `params`. It is sent to EyePop unchanged. */
export type SourceOptions = Omit<SetSource, 'type' | 'id' | 'url' | 'upload' | 'assetUuid' | 'group' | 'whip'>

/**
 * A photo in memory: a `File`, a `Blob` or its bytes, alone or as `file` beside its options.
 * An `assetUuid` is an image asset of a dataset.
 * A `group` is several images, in memory, by path or by address, looked at together to give one `Result`.
 */
export type Photo =
  | Blob
  | Uint8Array
  | ({ file: Blob | Uint8Array } & SourceOptions)
  | ({ assetUuid: string } & SourceOptions)
  | ({ group: (Blob | Uint8Array | string)[] } & SourceOptions)

/**
 * A video, a livestream or a photo behind an address, such as `'rtsp://front-door'` or `'https://example.com/clip.mp4'`,
 * or a file by its path, such as `'clip.mp4'`, alone or as `media` beside its options. A string without a scheme is a
 * path, which is read and uploaded in Node and is an error in a browser. `media` can also be a video in memory, a
 * `File` or a `Blob`. An `rtsp`, `rtsps`, `rtmp` or `rtmps` address, or `live: true`, plays as a livestream, which
 * reconnects when the connection drops.
 */
export type Media = string | ({ media: string | Blob } & SourceOptions)

/** What a run was given. */
export type Source = Photo | Media

/** What the Pop found in one frame. */
export type Prediction = FramePrediction & {
  /** Every object found. Empty when nothing was found. */
  objects: PredictedObject[]
}

/** One answer of a run, in the same shape for every source. */
export interface Result
  extends WithOwnFieldTypes<RunResult, { source: Source; predictions: Prediction[]; error?: EyePopError }> {}

/** What a run waits for, or a warning about it. */
export interface Status
  extends WithOwnFieldTypes<
    RunStatus,
    {
      state: StatusState | (string & {})
      error: EyePopError
    }
  > {}

/** The events of a run, by name. */
export interface RunEvents {
  /**
   * A `Result`: one for a photo, and one for each prediction EyePop sends for `media`, usually one per frame the
   * Pop looks at. A livestream that is read too slowly misses some. In a list, an item that failed gives one with
   * its `error`.
   */
  result: Result
  /** The run is over, or was stopped. */
  end: RunEnd
  /** The run failed. It ends with either one `end` or one `error`, never both. */
  error: EyePopError
  /** What the run waits for, or a warning, so an app can show it. It never ends the run. */
  status: Status
}

/**
 * A run in progress. Listen with `on`, which chains.
 *
 * Without an `error` listener, a failure is thrown.
 */
export interface Run {
  on<Event extends keyof RunEvents>(event: Event, callback: (value: RunEvents[Event]) => void): this
  /** Stops the run. It then gives one `end`, and no more results. An awaited run of a photo or a list of photos throws `stopped`. */
  stop(): void
}

/**
 * A Pop kept for many runs, from `eyepop.connect`. Each single photo in memory is its own request, a single asset or
 * group has a connection of its own, and the photos, assets and groups of a list share one. Each address, path or
 * video plays on a connection of its own, which closes when its run ends, so many livestreams play at once and each
 * reconnects or fails alone.
 */
export interface Pipeline {
  /** Sends one photo or group. Await it, or listen for its events. */
  run(photo: Photo): Run & Promise<Result>
  /** Sends many photos. Await it for a `Result` for each, in the same order, or listen for its events. */
  run(photos: Photo[]): Run & Promise<Result[]>
  /** Plays a video file, or a video, a livestream or a photo behind a path or an address. Listen for its events. */
  run(media: Media): Run
  /** Runs any mix of photos, paths and addresses, such as several cameras. Listen for its events. */
  run(sources: Source[]): Run
  /**
   * Runs a photo, a path or an address that is only known as a `Source`, such as `result.source`. A photo's run can be
   * awaited.
   */
  run(source: Source): Run | (Run & Promise<Result>)
  /** Ends every run in progress and its connection. The pipeline then refuses new runs. */
  close(): void
}

/** A recording, from `eyepop.recording`. Every time is in nanoseconds, as the `timestamp` of a prediction. */
export interface Recording {
  /** The first and the last moment EyePop holds now. */
  range(): Promise<{ start: number; end: number }>
  /**
   * The frame at a moment, as a JPEG. A moment that is not recorded yet is tried again for up to 30 seconds.
   *
   * @param options `box` cuts the frame to a predicted object, or to any `x`, `y`, `width` and `height`. `maxWidth` and `maxHeight` shrink it to fit.
   */
  frame(
    timestamp: number,
    options?: {
      box?: { x?: number; y?: number; width?: number; height?: number }
      maxWidth?: number
      maxHeight?: number
    },
  ): Promise<{ image: Blob; computeUnits: number }>
  /** An MP4 that streams, with its real bounds. An end that is not recorded yet is tried again for up to 30 seconds. */
  clip(
    start: number,
    end: number,
  ): Promise<{ video: ReadableStream<Uint8Array>; start: number; end: number; computeUnits: number }>
  /** How the upload to the dataset is doing, for a source with `dataset`. */
  datasetStatus(): Promise<DatasetStatus>
}

/** The SDK. */
export interface EyePop {
  /**
   * Finds what the Pop asks for in one photo, or in one group of images.
   *
   * @param pop An ability name, such as `'eyepop.person:latest'`, or a whole Pop.
   * @example const result = await eyepop.run('eyepop.person:latest', photo)
   */
  run(pop: string | Pop, photo: Photo, config?: Config): Run & Promise<Result>
  /**
   * Finds what the Pop asks for in many photos. One that fails gives a `Result` with its `error`.
   *
   * @param pop An ability name, such as `'eyepop.person:latest'`, or a whole Pop.
   * @example const results = await eyepop.run('eyepop.person:latest', photos)
   */
  run(pop: string | Pop, photos: Photo[], config?: Config): Run & Promise<Result[]>
  /**
   * Plays a video file, or a video, a livestream or a photo behind a path or an address, and closes the connection
   * when it ends.
   *
   * @param pop An ability name, such as `'eyepop.person:latest'`, or a whole Pop.
   * @example eyepop.run('eyepop.person:latest', 'rtsp://front-door').on('result', console.log)
   */
  run(pop: string | Pop, media: Media, config?: Config): Run
  /**
   * Runs any mix of photos, paths and addresses in one run, such as several cameras.
   *
   * @param pop An ability name, such as `'eyepop.person:latest'`, or a whole Pop.
   * @example eyepop.run('eyepop.person:latest', ['rtsp://front-door', 'rtsp://back-door']).on('result', console.log)
   */
  run(pop: string | Pop, sources: Source[], config?: Config): Run
  /**
   * Runs a photo, a path or an address that is only known as a `Source`, such as `result.source`. A photo's run can be
   * awaited.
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
  /**
   * Reads a recording back, during its run or later. It sends nothing until something is read.
   *
   * @param mediaId From a `Result` of a source with `mediaCacheSeconds` or `dataset`, or from its `recording` status.
   * @example const { image } = await eyepop.recording(result.mediaId).frame(result.predictions[0].timestamp)
   */
  recording(mediaId: string, config?: Config): Recording
  /** The version of this package. */
  version(): string
}
