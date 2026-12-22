/** Makes a switch over a closed union fail to compile when it misses a variant. */
export function unreachable(value: never): never {
  throw new Error(`a closed union holds an unknown variant: ${JSON.stringify(value)}`)
}
