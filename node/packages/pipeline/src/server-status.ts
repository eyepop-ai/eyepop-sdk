import type { Message } from './protocol.generated.ts'
import type { Status } from './types.ts'

export function statusOf(message: Message): Status | undefined {
  if (message.type === 'status') {
    const { type, id, ...status } = message
    return status
  }
  if (message.type === 'warning') {
    const { type, id, ...warning } = message
    return { ...warning, state: 'warning' }
  }
  if (message.type === 'start' && message.mediaId) return { state: 'recording', mediaId: message.mediaId }
  if (message.type === 'dropped') return { state: 'dropped', count: message.count ?? 0 }
  return undefined
}
