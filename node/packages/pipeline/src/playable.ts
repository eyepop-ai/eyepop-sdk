import type { Media, Photo, Source } from './types.ts'

export type Playable =
  { kind: 'photo'; photo: Photo } | { kind: 'video'; url: Media } | { kind: 'livestream'; url: Media }

export function playableOf(source: Source): Playable {
  if (typeof source !== 'string') return { kind: 'photo', photo: source }
  if (/^(rtsp|rtmp)s?:/i.test(source)) return { kind: 'livestream', url: source }
  return { kind: 'video', url: source }
}
