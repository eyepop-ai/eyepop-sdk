import type { Prediction as FramePrediction } from './protocol.generated.ts'
import type { Prediction } from './types.ts'

export function withObjects(prediction: FramePrediction): Prediction {
  return { ...prediction, objects: prediction.objects ?? [] }
}
