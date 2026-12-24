import type { Pop } from './protocol.generated.ts'

export function popFrom(pop: string | Pop): Pop {
  return typeof pop === 'string' ? { components: [{ type: 'inference', ability: pop }] } : pop
}
