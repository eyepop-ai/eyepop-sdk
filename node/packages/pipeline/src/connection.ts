import { type TokenStore, tokenFor } from './clients/compute-api.ts'
import type { Context } from './context.ts'
import { EyePopError } from './error.ts'
import type { Pop } from './protocol.generated.ts'
import { within } from './retry.ts'
import { ask, openSocket, quit, type Socket } from './socket.ts'

export interface Connection {
  readonly context: Context
  readonly tokens: TokenStore
  readonly pop: Pop
  readonly state: { socket?: Promise<Socket> | undefined; expiredToken?: string }
}

export function newConnection(context: Context, tokens: TokenStore, pop: Pop): Connection {
  return { context, tokens, pop, state: {} }
}

export function socketOf(connection: Connection): Promise<Socket> {
  const { state } = connection
  if (state.socket) return state.socket
  const socketOpening = opened(connection)
  const forgetClosedSocket = () => {
    if (state.socket === socketOpening) state.socket = undefined
  }
  socketOpening.then(({ closed }) => closed.promise.then(forgetClosedSocket), forgetClosedSocket)
  state.socket = socketOpening
  return socketOpening
}

export function closeConnection({ state }: Connection): void {
  state.socket?.then(quit, alreadyReportedToItsRun)
}

async function opened({ context, tokens, pop, state }: Connection): Promise<Socket> {
  const token = await tokenFor(tokens, context, state.expiredToken)
  if (token === state.expiredToken) throw new EyePopError('unauthorized')

  const socket = await openSocket(context, token)
  socket.closed.promise.then((reason) => {
    if (reason === 'credential_expired') state.expiredToken = token
  })
  try {
    const popAnswered = ask(socket, { type: 'setPop', id: 'pop', pop }, ({ type }) => type === 'result')
    await within(context, popAnswered)
  } catch (error) {
    quit(socket)
    throw error
  }
  return socket
}

const alreadyReportedToItsRun = () => {}
