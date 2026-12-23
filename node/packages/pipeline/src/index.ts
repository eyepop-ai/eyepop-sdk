import { createRun } from './run.ts'

declare const __VERSION__: string

export const eyepop = {
  run: createRun({ fetch: globalThis.fetch, env: globalThis.process?.env ?? {} }),
  version: (): string => __VERSION__,
}

export type { Config } from './config.ts'
export { EyePopError } from './error.ts'
export type {
  Camera,
  CameraDistortion,
  CameraExtrinsics,
  CameraExtrinsicsRotation,
  CameraExtrinsicsTranslation,
  CameraIntrinsics,
  ComponentParams,
  Contour,
  Depth,
  DroppedMessage,
  EndMessage,
  Mask,
  Point,
  Pop,
  PredictedClass,
  PredictedKeyPoint,
  PredictedKeyPoints,
  PredictedMesh,
  PredictedObject,
  PredictedText,
  PredictedTokens,
  PredictionMessage,
  Roi,
  RoiContour,
  RoiContourPoint,
  RoiRectangle,
  SourceDefaults,
  StartMessage,
  TrackEvent,
  UsageMessage,
} from './protocol.ts'
export type { Photo, Prediction } from './upload-photo.ts'
