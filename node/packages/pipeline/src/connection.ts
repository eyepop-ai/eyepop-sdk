import type { TokenStore } from './clients/compute-api.ts'
import type { Context } from './context.ts'
import { EyePopError } from './error.ts'
import type { Pop } from './protocol.generated.ts'
import { within } from './retry.ts'
import { openSocket, type Socket } from './socket.ts'

export interface Connection {
  context: Context
  socket(): Promise<Socket>
  close(): void
}

export function createConnection(context: Context, tokens: TokenStore, pop: Pop): Connection {
  let current: Promise<Socket> | undefined
  let expiredToken: string | undefined

  async function open(): Promise<Socket> {
    const token = await tokens.token(context, expiredToken)
    if (token === expiredToken) throw new EyePopError('unauthorized')

    const socket = await openSocket(context, token)
    socket.closed.then((reason) => {
      if (reason === 'credential_expired') expiredToken = token
    })
    try {
      await within(
        context,
        socket.ask({ type: 'setPop', id: 'pop', pop }, ({ type }) => type === 'result'),
      )
    } catch (error) {
      socket.close()
      throw error
    }
    return socket
  }

  function socket(): Promise<Socket> {
    if (current) return current
    const opening = open()
    const forget = () => {
      if (current === opening) current = undefined
    }
    opening.then(({ closed }) => closed.then(forget), forget)
    current = opening
    return opening
  }

  const alreadyReportedToItsRun = () => {}

  return {
    context,
    socket,
    close: () => {
      current?.then(({ close }) => close(), alreadyReportedToItsRun)
    },
  }
}
