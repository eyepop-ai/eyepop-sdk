import { withObjects } from './prediction.ts'
import type { Message } from './protocol.generated.ts'
import type { Photo, Prediction, Result } from './types.ts'

export interface PhotoAnswer {
  readonly predictions: Prediction[]
  readonly milliComputeUnits: number
}

type On<Heard extends Message> = (answer: PhotoAnswer, message: Heard) => PhotoAnswer
type Collectors = { [Type in Message['type']]?: On<Extract<Message, { type: Type }>> }

export const noAnswer = (): PhotoAnswer => ({ predictions: [], milliComputeUnits: 0 })

const total = (answer: PhotoAnswer, { milliComputeUnits = answer.milliComputeUnits }): PhotoAnswer => ({
  ...answer,
  milliComputeUnits,
})

const collectors: Collectors = {
  prediction: (answer, { prediction }) => ({
    ...answer,
    predictions: [...answer.predictions, withObjects(prediction)],
  }),
  usage: total,
  end: total,
}

export function collect(answer: PhotoAnswer, message: Message): PhotoAnswer {
  if (!Object.hasOwn(collectors, message.type)) return answer
  return (collectors[message.type] as On<Message>)(answer, message)
}

export function resultOf(source: Photo, { predictions, milliComputeUnits }: PhotoAnswer): Result {
  return { source, predictions, computeUnits: milliComputeUnits / 1000 }
}
