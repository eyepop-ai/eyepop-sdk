import type { Media, Photo, Source, SourceOptions } from './types.ts'

export type Image = Blob | Uint8Array

interface Single {
  source: Photo
  options: SourceOptions
}

interface PlayedMedia {
  source: Media
  media: string | Blob
  options: SourceOptions
}

export type PlayableFile = Single & { kind: 'photo'; file: Image }

export type PlayableOverSocket =
  (Single & { kind: 'asset'; assetUuid: string }) | (Single & { kind: 'group'; members: (Image | string)[] })

export type PlayablePhoto = PlayableFile | PlayableOverSocket

export type Playable =
  | PlayablePhoto
  | (PlayedMedia & { kind: 'video' })
  | (PlayedMedia & { kind: 'livestream' })
  | { kind: 'list'; sources: Source[] }

export function playableOf(source: Source): Exclude<Playable, { kind: 'list' }>
export function playableOf(source: Source | Source[]): Playable
export function playableOf(source: Source | Source[]): Playable {
  if (Array.isArray(source)) return { kind: 'list', sources: source }
  if (typeof source === 'string') return mediaOf(source, source, {})
  if ('media' in source) {
    const { media, ...options } = source
    return mediaOf(source, media, options)
  }
  if ('file' in source) {
    const { file, ...options } = source
    return { kind: 'photo', source, file, options }
  }
  if ('assetUuid' in source) {
    const { assetUuid, ...options } = source
    return { kind: 'asset', source, assetUuid, options }
  }
  if ('group' in source) {
    const { group, ...options } = source
    return { kind: 'group', source, members: group, options }
  }
  return { kind: 'photo', source, file: source, options: {} }
}

function mediaOf(source: Media, media: string | Blob, options: SourceOptions): Playable {
  const isLivestream = options.live === true || (typeof media === 'string' && /^(rtsp|rtmp)s?:/i.test(media))
  return { kind: isLivestream ? 'livestream' : 'video', source, media, options }
}
