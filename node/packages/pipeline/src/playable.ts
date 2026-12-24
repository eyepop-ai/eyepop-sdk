import type { Media, Photo, Source } from './types.ts'

export type Playable = { kind: 'photo'; photo: Photo } | { kind: 'video' | 'livestream'; url: Media }

export function playableOf(source: Source): Playable {
  if (typeof source !== 'string') return { kind: 'photo', photo: source }
  return { kind: /^(rtsp|rtmp)s?:/i.test(source) ? 'livestream' : 'video', url: source }
}
