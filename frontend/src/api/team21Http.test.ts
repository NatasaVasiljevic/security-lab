import { describe, expect, it } from 'vitest'
import { call, Team21ApiError } from './team21Http'
import type { ErrorCatalog } from './team21Http'

// Shared Team 21 error mapping: only exact, own catalog entries count, and a reason only with its status.

const catalog: ErrorCatalog = {
  details: new Map([
    ['Known.', { message: 'Poznato.', reason: 'known', status: 409 }],
  ]),
}

const problemSend = (status: number, detail: unknown) => async () =>
  new Response(JSON.stringify({ status, detail }), { status })

async function failure(status: number, detail: unknown) {
  return call(problemSend(status, detail), '/api/x', {}, catalog).catch((error: unknown) => error)
}

describe('known server texts', () => {
  it('maps an exact text with its expected status to the message and reason', async () => {
    expect(await failure(409, 'Known.')).toMatchObject({ kind: 'conflict', message: 'Poznato.', reason: 'known' })
  })

  it.each([500, 400, 404])('ignores the text and the reason under status %i', async status => {
    const error = await failure(status, 'Known.')

    expect(error).toBeInstanceOf(Team21ApiError)
    expect(error).toMatchObject({ reason: null })
    expect((error as Error).message).not.toBe('Poznato.')
  })

  it.each(['__proto__', 'constructor', 'toString', 'hasOwnProperty', 'valueOf'])(
    'treats the inherited object key %j as unknown',
    async detail => {
      expect(await failure(409, detail)).toMatchObject({
        kind: 'conflict',
        message: 'Izmena nije moguća u trenutnom stanju.',
        reason: null,
      })
    },
  )

  it.each([null, 42, { message: 'x' }, ['Known.']])('treats a non-string detail %j as unknown', async detail => {
    expect(await failure(409, detail)).toMatchObject({ reason: null, message: 'Izmena nije moguća u trenutnom stanju.' })
  })

  it('treats a body that is not JSON as unknown', async () => {
    const send = async () => new Response('<html>proxy error</html>', { status: 502 })
    const error = await call(send, '/api/x', {}, catalog).catch((e: unknown) => e)

    expect(error).toMatchObject({ kind: 'unknown', message: 'Zahtev nije uspeo. Pokušaj ponovo.', status: 502 })
  })
})
