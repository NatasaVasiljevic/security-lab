import { describe, expect, it, vi } from 'vitest'
import { courseService } from '../services/courseService'
import { callJson, callNoContent } from './team21Http'
import type { ErrorCatalog, Team21Result } from './team21Http'
import { arrayOf } from './team21Validation'

// Shared Team 21 error mapping: only exact, own catalog entries count, and a reason only with its status.

const catalog: ErrorCatalog = {
  details: new Map([
    ['Known.', { message: 'Poznato.', reason: 'known', status: 409 }],
  ]),
}

// The contract of the made-up endpoint /api/x: an array of numbers
const isNumbers = arrayOf((value: unknown): value is number => typeof value === 'number')

const problemSend = (status: number, detail: unknown) => async () =>
  new Response(JSON.stringify({ status, detail }), { status })

async function errorOf<T>(pending: Promise<Team21Result<T>>) {
  const result = await pending
  expect(result.ok).toBe(false)
  return result.ok ? undefined : result.error
}

const failure = (status: number, detail: unknown) => errorOf(callJson(problemSend(status, detail), '/api/x', {}, catalog, isNumbers))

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

  // BL-M2-04: an unreadable success body is an invalid answer (was a generic 'unknown' before), so a
  // read and an unconfirmed change can be told apart from an ordinary failure
  it('treats a successful answer whose body is not JSON as a failure, not an exception', async () => {
    const send = async () => new Response('not json', { status: 200 })

    expect(await callJson(send, '/api/x', {}, catalog, isNumbers)).toEqual({
      ok: false,
      error: { kind: 'invalidResponse', message: 'API je vratio neispravne podatke.', reason: null, status: 200 },
    })
  })

  it('treats a body that is not JSON as unknown', async () => {
    const send = async () => new Response('<html>proxy error</html>', { status: 502 })
    const error = await errorOf(callJson(send, '/api/x', {}, catalog, isNumbers))

    expect(error).toMatchObject({ kind: 'unknown', message: 'Zahtev nije uspeo. Pokušaj ponovo.', status: 502 })
  })
})

// Result Pattern (#323): an expected failure is a value. No call rejects, whatever the outcome.
describe('result contract', () => {
  const answer = (status: number, body = '{}') => async () => new Response(status === 204 ? null : body, { status })

  it.each([400, 401, 403, 404, 409, 422, 429, 500, 502, 503])('HTTP %i resolves to ok: false, never rejects', async status => {
    const pending = callJson(answer(status), '/api/x', {}, catalog, isNumbers)

    await expect(pending).resolves.toMatchObject({ ok: false, error: { status } })
  })

  it.each([
    ['fetch failure', new TypeError('Failed to fetch')],
    ['abort', new DOMException('aborted', 'AbortError')],
    ['shared transport error', new Error('The API could not be reached.')],
  ])('%s resolves to a network failure with status 0', async (_, thrown) => {
    const send = async () => { throw thrown }

    await expect(callJson(send, '/api/x', {}, catalog, isNumbers)).resolves.toEqual({
      ok: false,
      error: { kind: 'network', message: 'API nije dostupan. Pokušaj ponovo.', reason: null, status: 0 },
    })
  })

  it('a successful answer without a body resolves to ok: true', async () => {
    expect(await callNoContent(answer(204), '/api/x', { method: 'POST' }, catalog)).toEqual({ ok: true, data: undefined })
  })

  it('a successful JSON answer resolves to ok: true with the data', async () => {
    expect(await callJson(answer(200, '[1,2]'), '/api/x', {}, catalog, isNumbers)).toEqual({ ok: true, data: [1, 2] })
  })
})

it.each([401, 403, 503])('the LAB course adapter resolves HTTP %i to a failure result', async status => {
  const fetch = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(new Response('{}', { status }))
  try {
    await expect(courseService.listCourses()).resolves.toMatchObject({ ok: false, error: { status } })
  } finally {
    fetch.mockRestore()
  }
})

// Static guard for the rule itself: the Team 21 frontend modules contain no `throw`
describe('no thrown exceptions in Team 21 frontend modules', () => {
  const sources = {
    ...import.meta.glob(['./team21Http.ts', './team21Validation.ts', './courses.ts', './acc06.ts'], { query: '?raw', import: 'default', eager: true }),
    ...import.meta.glob(['../hooks/useTeam21Action.ts', '../pages/CoursesPage.tsx', '../services/courseService.ts'], { query: '?raw', import: 'default', eager: true }),
    ...import.meta.glob('../components/acc06/*.tsx', { query: '?raw', import: 'default', eager: true }),
    ...import.meta.glob('../components/team21/*.tsx', { query: '?raw', import: 'default', eager: true }),
  } as Record<string, string>

  // Exactly these 11 production modules, each non-empty, so a moved or renamed file cannot make the
  // check below pass with nothing to check
  const expected = [
    './acc06.ts',
    './courses.ts',
    './team21Http.ts',
    './team21Validation.ts',
    '../components/acc06/Acc06.tsx',
    '../components/acc06/GroupManagement.tsx',
    '../components/acc06/StudentMaterials.tsx',
    '../components/team21/Team21ErrorBoundary.tsx',
    '../hooks/useTeam21Action.ts',
    '../pages/CoursesPage.tsx',
    '../services/courseService.ts',
  ]

  it('covers exactly the intended production modules', () => {
    const covered = Object.keys(sources).filter(path => !path.includes('.test.'))
    expect([...covered].sort()).toEqual([...expected].sort())
    for (const path of covered) expect(sources[path].length, path).toBeGreaterThan(100)
  })

  it.each(Object.keys(sources).filter(path => !path.includes('.test.')))('%s has no explicit exception channel', path => {
    const code = sources[path]
      .replace(/\/\*[\s\S]*?\*\//g, '')
      .replace(/\/\/.*$/gm, '')
    expect(code).not.toMatch(/\bthrow\b|\bPromise\s*\.\s*reject\s*\(/)
  })
})

// BL-M2-04: a JSON success body is data only after its validator accepts it
describe('runtime validation of a successful answer', () => {
  const answer = (status: number, body: string) => async () => new Response(body, { status })
  const invalid = (status: number) => ({
    ok: false,
    error: { kind: 'invalidResponse', message: 'API je vratio neispravne podatke.', reason: null, status },
  })
  const unconfirmed = (status: number) => ({
    ok: false,
    error: {
      kind: 'invalidResponse',
      message: 'Server nije potvrdio izmenu. Osveži prikaz i proveri trenutno stanje pre nego što pokušaš ponovo.',
      reason: 'unconfirmed',
      status,
    },
  })

  it.each([
    ['an object instead of an array', '{"items":[1]}'],
    ['null', 'null'],
    ['an array with a wrong element', '[1,"2"]'],
    ['an array with null', '[1,null]'],
  ])('a read answered with %s is invalid, with the real status, and shows none of it', async (_, body) => {
    const result = await callJson(answer(200, body), '/api/x', {}, catalog, isNumbers)

    expect(result).toEqual(invalid(200))
    expect(JSON.stringify(result)).not.toContain('items')
  })

  it('an empty array is valid data, not an error', async () => {
    expect(await callJson(answer(200, '[]'), '/api/x', {}, catalog, isNumbers)).toEqual({ ok: true, data: [] })
  })

  it.each(['POST', 'DELETE', 'post'])('a malformed 2xx answer to %s is unconfirmed, not failed and not success', async method => {
    expect(await callJson(answer(201, '{"id":1}'), '/api/x', { method }, catalog, isNumbers)).toEqual(unconfirmed(201))
    expect(await callJson(answer(201, 'not json'), '/api/x', { method }, catalog, isNumbers)).toEqual(unconfirmed(201))
  })

  it('204 No Content stays a success where no body is needed', async () => {
    const send = async () => new Response(null, { status: 204 })

    expect(await callNoContent(send, '/api/x', { method: 'DELETE' }, catalog)).toEqual({ ok: true, data: undefined })
  })

  it('204 where JSON is required is an invalid answer, never empty data', async () => {
    const send = async () => new Response(null, { status: 204 })

    expect(await callJson(send, '/api/x', {}, catalog, isNumbers)).toEqual(invalid(204))
  })
})

describe('HTTP 503 and the other statuses', () => {
  const unavailable: ErrorCatalog = {
    details: new Map([
      ['Down.', { message: 'Privremeno nedostupno.', status: 503 }],
      ['Not confirmed.', { message: 'Nije potvrđeno.', reason: 'unconfirmed', status: 503 }],
    ]),
  }
  const answer = (status: number, detail: unknown) => async () =>
    new Response(JSON.stringify({ status, detail }), { status })
  const errorFor = (status: number, detail: unknown) =>
    errorOf(callJson(answer(status, detail), '/api/x', { method: 'POST' }, unavailable, isNumbers))

  it('a generic 503 is unavailable with a fixed message, not session expiry, denial or missing data', async () => {
    expect(await errorFor(503, 'Npgsql.NpgsqlException: Host=db;Password=secret')).toEqual({
      kind: 'unavailable',
      message: 'Servis je privremeno nedostupan. Pokušaj ponovo kasnije.',
      reason: null,
      status: 503,
    })
  })

  it('maps the known 503 texts, and only under 503', async () => {
    expect(await errorFor(503, 'Down.')).toMatchObject({ kind: 'unavailable', message: 'Privremeno nedostupno.', reason: null })
    expect(await errorFor(503, 'Not confirmed.')).toMatchObject({ kind: 'unavailable', message: 'Nije potvrđeno.', reason: 'unconfirmed' })
    expect(await errorFor(500, 'Not confirmed.')).toMatchObject({ kind: 'unknown', reason: null, message: 'Zahtev nije uspeo. Pokušaj ponovo.' })
    expect(await errorFor(409, 'Down.')).toMatchObject({ kind: 'conflict', reason: null })
  })

  it.each([
    [401, 'unauthorized'],
    [403, 'forbidden'],
    [404, 'notFound'],
    [409, 'conflict'],
    [422, 'validation'],
    [503, 'unavailable'],
  ])('HTTP %i keeps its own kind %s', async (status, kind) => {
    expect(await errorFor(status, 'Password=secret')).toMatchObject({ kind, status, reason: null })
    expect(JSON.stringify(await errorFor(status, 'Password=secret'))).not.toContain('secret')
  })
})
