export function blobPartOf(image: Blob | Uint8Array): Blob | Uint8Array<ArrayBuffer> {
  return ArrayBuffer.isView(image) ? new Uint8Array(image) : image
}
