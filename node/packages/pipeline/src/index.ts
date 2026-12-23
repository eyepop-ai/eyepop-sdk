import { run } from './run'

declare const __VERSION__: string

export const eyepop = { run, version: (): string => __VERSION__ }

export type { Config } from './config'
export { EyePopError } from './error'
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
} from './protocol'
export type { Photo, Prediction } from './run'
