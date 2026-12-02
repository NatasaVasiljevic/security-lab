import { describe, expect, it } from 'vitest'
import { callJson, callNoContent } from './team21Http'
import type { ErrorCatalog, Team21Result } from './team21Http'

// Shared Team 21 error mapping: only exact, own catalog entries count, and a reason only with its status.

const catalog: ErrorCatalog = {
  details: new Map([
    ['Known.', { message: 'Poznato.', reason: 'known', status: 409 }],
  ]),
}

const problemSend = (status: number, detail: unknown) => async () =>
  new Response(JSON.stringify({ status, detail }), { status })

async function errorOf<T>(pending: Promise<Team21Result<T>>) {
  const result = await pending
  expect(result.ok).toBe(false)
  return result.ok ? undefined : result.error
}

const failure = (status: number, detail: unknown) => errorOf(callJson(problemSend(status, detail), '/api/x', {}, catalog))

describe('known server texts', () => {
  it('maps an exact text with its expected status to the message and reason', async () => {
    expect(await failure(409, 'Known.')).toMatchObject({ kind: 'conflict', message: 'Poznato.', reason: 'known' })
  })

  it.each([500, 400, 404])('ignores the text and the reason under status %i', async status => {
    const error = await failure(status, 'Known.')

    expect(error).toMatchObject({ reason: null })
    expect(error?.message).not.toBe('Poznato.')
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

  it('treats a successful answer whose body is not JSON as a failure, not an exception', async () => {
    const send = async () => new Response('not json', { status: 200 })

    expect(await callJson(send, '/api/x', {}, catalog)).toEqual({
      ok: false,
      error: { kind: 'unknown', message: 'Zahtev nije uspeo. Pokušaj ponovo.', reason: null, status: 200 },
    })
  })

  it('treats a body that is not JSON as unknown', async () => {
    const send = async () => new Response('<html>proxy error</html>', { status: 502 })
    const error = await errorOf(callJson(send, '/api/x', {}, catalog))

    expect(error).toMatchObject({ kind: 'unknown', message: 'Zahtev nije uspeo. Pokušaj ponovo.', status: 502 })
  })
})

// Result Pattern (#323): an expected failure is a value. No call rejects, whatever the outcome.
describe('result contract', () => {
  const answer = (status: number, body = '{}') => async () => new Response(status === 204 ? null : body, { status })

  it.each([400, 401, 403, 404, 409, 422, 429, 500, 502, 503])('HTTP %i resolves to ok: false, never rejects', async status => {
    const pending = callJson(answer(status), '/api/x', {}, catalog)

    await expect(pending).resolves.toMatchObject({ ok: false, error: { status } })
  })

  it.each([
    ['fetch failure', new TypeError('Failed to fetch')],
    ['abort', new DOMException('aborted', 'AbortError')],
    ['shared transport error', new Error('The API could not be reached.')],
  ])('%s resolves to a network failure with status 0', async (_, thrown) => {
    const send = async () => { throw thrown }

    await expect(callJson(send, '/api/x', {}, catalog)).resolves.toEqual({
      ok: false,
      error: { kind: 'network', message: 'API nije dostupan. Pokušaj ponovo.', reason: null, status: 0 },
    })
  })

  it('a successful answer without a body resolves to ok: true', async () => {
    expect(await callNoContent(answer(204), '/api/x', { method: 'POST' }, catalog)).toEqual({ ok: true, data: undefined })
  })

  it('a successful JSON answer resolves to ok: true with the data', async () => {
    expect(await callJson(answer(200, '[1,2]'), '/api/x', {}, catalog)).toEqual({ ok: true, data: [1, 2] })
  })
})

// Static guard for the rule itself: the Team 21 frontend modules contain no `throw`
describe('no thrown exceptions in Team 21 frontend modules', () => {
  const sources = {
    ...import.meta.glob(['./team21Http.ts', './courses.ts', './acc06.ts'], { query: '?raw', import: 'default', eager: true }),
    ...import.meta.glob(['../hooks/useTeam21Action.ts', '../pages/CoursesPage.tsx'], { query: '?raw', import: 'default', eager: true }),
    ...import.meta.glob('../components/acc06/*.tsx', { query: '?raw', import: 'default', eager: true }),
  } as Record<string, string>

  // Exactly these 8 production modules, each non-empty, so a moved or renamed file cannot make the
  // check below pass with nothing to check
  const expected = [
    './acc06.ts',
    './courses.ts',
    './team21Http.ts',
    '../components/acc06/Acc06.tsx',
    '../components/acc06/GroupManagement.tsx',
    '../components/acc06/StudentMaterials.tsx',
    '../hooks/useTeam21Action.ts',
    '../pages/CoursesPage.tsx',
  ]

  it('covers exactly the intended production modules', () => {
    const covered = Object.keys(sources).filter(path => !path.includes('.test.'))
    expect([...covered].sort()).toEqual([...expected].sort())
    for (const path of covered) expect(sources[path].length, path).toBeGreaterThan(100)
  })

  it.each(Object.keys(sources).filter(path => !path.includes('.test.')))('%s has no throw statement', path => {
    const code = sources[path]
      .replace(/\/\*[\s\S]*?\*\//g, '')
      .replace(/\/\/.*$/gm, '')
    expect(code).not.toMatch(/\bthrow\b/)
  })
})
