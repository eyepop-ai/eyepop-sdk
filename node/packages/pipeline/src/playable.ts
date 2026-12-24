import type { Media, Photo, Source } from './types.ts'

export type Playable =
  | { kind: 'photo'; photo: Photo }
  | { kind: 'video'; url: Media }
  | { kind: 'livestream'; url: Media }
  | { kind: 'list'; sources: Source[] }

export function playableOf(source: Source | Source[]): Playable {
  if (Array.isArray(source)) return { kind: 'list', sources: source }
  if (typeof source !== 'string') return { kind: 'photo', photo: source }
  if (/^(rtsp|rtmp)s?:/i.test(source)) return { kind: 'livestream', url: source }
  return { kind: 'video', url: source }
}
