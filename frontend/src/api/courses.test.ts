import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Mock } from 'vitest'
import { apiFetch } from '../auth/apiClient'
import { CSRF_COOKIE, CSRF_HEADER, CSRF_TOKEN_URL } from '../auth/csrf'
import { archiveCourse, createCourse, getCourse, listCourses } from './courses'
import type { Send, Team21Result } from './team21Http'

// ACC-01 course API over the app's real transport: session cookie, CSRF, no client identity, safe errors.

type Call = { url: string; init?: RequestInit }

const id = '21000000-0000-0000-0000-000000000001'
const course = { id, code: 'OIB-2026', name: 'OIB', description: '', status: 'Active', createdAt: '2026-11-01T00:00:00Z', archivedAt: null }

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, detail: string) => json(status, { status, detail })

// Expected failures are values: the call resolves with ok: false and never rejects
async function errorOf<T>(pending: Promise<Team21Result<T>>) {
  const result = await pending
  expect(result.ok).toBe(false)
  return result.ok ? undefined : result.error
}

let calls: Call[]
let onUnauthorized: Mock<() => void>
let send: Send

function serve(handler: (call: Call) => Response) {
  vi.stubGlobal('fetch', vi.fn(async (url: RequestInfo | URL, init?: RequestInit) => {
    const call = { url: String(url), init }
    calls.push(call)
    if (call.url === CSRF_TOKEN_URL) return json(200, { token: 'fresh-token' })
    return handler(call)
  }))
}

const headers = (call: Call) => new Headers(call.init?.headers)
const apiCalls = () => calls.filter(call => call.url !== CSRF_TOKEN_URL)

beforeEach(() => {
  calls = []
  onUnauthorized = vi.fn<() => void>()
  send = (input, init) => apiFetch(input, init, onUnauthorized)
  Object.defineProperty(document, 'cookie', { configurable: true, get: () => `${CSRF_COOKIE}=cookie-token` })
})

afterEach(() => {
  vi.unstubAllGlobals()
  Reflect.deleteProperty(document, 'cookie')
})

describe('session transport', () => {
  it('reads persisted courses with the session only, without a test identity or CSRF header', async () => {
    serve(call => call.url === '/api/courses' ? json(200, [course]) : json(200, course))

    expect(await listCourses(send)).toEqual({ ok: true, data: [course] })
    expect(await getCourse(send, id)).toEqual({ ok: true, data: course })

    expect(apiCalls().map(call => call.url)).toEqual(['/api/courses', `/api/courses/${id}`])
    for (const call of apiCalls()) {
      expect(call.init?.credentials).toBe('same-origin')
      expect(headers(call).has('X-Test-User')).toBe(false)
      expect(headers(call).has(CSRF_HEADER)).toBe(false)
    }
  })

  it('creates and archives with the CSRF token and no actor id', async () => {
    serve(call => call.url.endsWith('/archive') ? new Response(null, { status: 204 }) : json(201, course))

    await createCourse(send, { code: 'OIB-2026', name: 'OIB', description: null })
    await archiveCourse(send, id)

    const [create, archive] = apiCalls()
    expect(create.init?.method).toBe('POST')
    expect(JSON.parse(String(create.init?.body))).toEqual({ code: 'OIB-2026', name: 'OIB', description: null })
    expect(archive.url).toBe(`/api/courses/${id}/archive`)
    expect(archive.init?.method).toBe('POST')
    for (const call of [create, archive]) {
      expect(headers(call).get(CSRF_HEADER)).toBe('cookie-token')
      expect(headers(call).has('X-Test-User')).toBe(false)
    }
  })

  it('repeats a create once with a fresh token after 403 csrf_invalid', async () => {
    let first = true
    serve(() => {
      if (first) {
        first = false
        return json(403, { code: 'csrf_invalid' })
      }
      return json(201, course)
    })

    expect(await createCourse(send, { code: 'OIB-2026', name: 'OIB' })).toEqual({ ok: true, data: course })
    expect(apiCalls().map(call => headers(call).get(CSRF_HEADER))).toEqual(['cookie-token', 'fresh-token'])
  })

  it('signs the user out on 401', async () => {
    serve(() => problem(401, 'Sign in first.'))

    expect(await errorOf(listCourses(send))).toMatchObject({ kind: 'unauthorized' })
    expect(onUnauthorized).toHaveBeenCalledTimes(1)
  })
})

describe('errors', () => {
  it.each([
    [403, 'Not allowed to create courses.', 'forbidden', 'Nemaš pravo da kreiraš kurs.', null],
    [404, 'Course not found.', 'notFound', 'Kurs nije dostupan.', null],
    [409, 'Course code already exists.', 'conflict', 'Kurs sa tom šifrom već postoji.', null],
    [409, 'Course was modified concurrently. Please retry.', 'conflict',
      'Kurs je u međuvremenu izmenjen. Lista je osvežena, pokušaj ponovo.', 'courseChanged'],
    [422, 'Course code is required.', 'validation', 'Šifra kursa je obavezna.', null],
    [400, 'The JSON value could not be converted', 'badRequest', 'Zahtev nije ispravan.', null],
    [500, 'Npgsql.PostgresException: Host=db;Password=secret', 'unknown', 'Zahtev nije uspeo. Pokušaj ponovo.', null],
  ])('HTTP %i "%s" becomes a safe %s message', async (status, detail, kind, message, reason) => {
    serve(() => problem(status, detail))

    const error = await errorOf(createCourse(send, { code: 'X', name: 'X' }))

    expect(error).toMatchObject({ kind, message, reason, status })
    expect(error?.message).not.toContain('Password')
  })

  it('a 404 without a known text is still a safe course message', async () => {
    serve(() => json(404, {}))

    expect(await errorOf(getCourse(send, id))).toMatchObject({ kind: 'notFound', message: 'Kurs nije dostupan.' })
  })

  it('turns an unreachable API into a network error', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => { throw new TypeError('Failed to fetch') }))

    expect(await errorOf(listCourses(send))).toMatchObject({ kind: 'network' })
  })
})
