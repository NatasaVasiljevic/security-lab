import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Mock } from 'vitest'
import { apiFetch } from '../auth/apiClient'
import { CSRF_COOKIE, CSRF_HEADER, CSRF_TOKEN_URL } from '../auth/csrf'
import {
  addMember,
  createGroup,
  isAccountId,
  listGroups,
  removeMember,
} from './acc06'
import type { Send, Team21Result } from './acc06'
import { listCourses } from './courses'

// ACC-06 API client over the app's real transport (apiFetch + csrfFetch): session cookie, CSRF header,
// no client-chosen identity, and only safe, known messages from the server.

type Call = { url: string; init?: RequestInit }

const course = '21000000-0000-0000-0000-000000000001'
const group = 'a0000000-0000-0000-0000-00000000000a'
const student = '00000000-0000-0000-0000-00000000000a'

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
  Object.defineProperty(document, 'cookie', {
    configurable: true,
    get: () => `${CSRF_COOKIE}=cookie-token`,
  })
})

afterEach(() => {
  vi.unstubAllGlobals()
  Reflect.deleteProperty(document, 'cookie')
})

describe('session transport', () => {
  it('reads with the session cookie only: no test identity and no CSRF header on GET', async () => {
    serve(() => json(200, []))

    await listCourses(send)
    await listGroups(send, course)

    expect(apiCalls().map(call => call.url)).toEqual(['/api/courses', `/api/courses/${course}/groups`])
    for (const call of apiCalls()) {
      expect(call.init?.credentials).toBe('same-origin')
      expect(headers(call).has('X-Test-User')).toBe(false)
      expect(headers(call).has(CSRF_HEADER)).toBe(false)
    }
  })

  it('sends the CSRF token and a JSON body on POST and DELETE, never an actor id', async () => {
    serve(call => call.init?.method === 'DELETE'
      ? new Response(null, { status: 204 })
      : json(201, { id: 'm1', groupId: group, userId: student, joinedAt: '2026-11-30T10:00:00Z' }))

    await addMember(send, course, group, student)
    await removeMember(send, course, group, student)

    const [post, remove] = apiCalls()
    expect(post.url).toBe(`/api/courses/${course}/groups/${group}/members`)
    expect(post.init?.method).toBe('POST')
    expect(JSON.parse(String(post.init?.body))).toEqual({ userId: student })
    expect(headers(post).get('Content-Type')).toBe('application/json')
    expect(remove.url).toBe(`/api/courses/${course}/groups/${group}/members/${student}`)
    for (const call of [post, remove]) {
      expect(headers(call).get(CSRF_HEADER)).toBe('cookie-token')
      expect(headers(call).has('X-Test-User')).toBe(false)
    }
  })

  it('repeats a POST once with a fresh token after 403 csrf_invalid', async () => {
    let first = true
    serve(() => {
      if (first) {
        first = false
        return json(403, { code: 'csrf_invalid' })
      }
      return json(201, { id: 'g1', courseId: course, name: 'A', status: 'Active' })
    })

    expect(await createGroup(send, course, 'A')).toMatchObject({ ok: true, data: { id: 'g1' } })
    expect(apiCalls().map(call => headers(call).get(CSRF_HEADER))).toEqual(['cookie-token', 'fresh-token'])
  })

  it('an aborted request never signs the user out, even if the server would have answered 401', async () => {
    // Behaves like the browser fetch: an abort rejects with AbortError and no response is delivered
    let answer!: () => void
    vi.stubGlobal('fetch', vi.fn((_url: RequestInfo | URL, init?: RequestInit) =>
      new Promise<Response>((resolve, reject) => {
        init?.signal?.addEventListener('abort', () => reject(new DOMException('aborted', 'AbortError')))
        answer = () => resolve(problem(401, 'Sign in first.'))
      })))
    const controller = new AbortController()

    const pending = listGroups(send, course, controller.signal)
    controller.abort()
    answer()

    expect(await errorOf(pending)).toMatchObject({ kind: 'network' })
    expect(onUnauthorized).not.toHaveBeenCalled()
  })

  it('reports a 401 to the session owner, which signs the user out', async () => {
    serve(() => problem(401, 'Sign in first.'))

    expect(await errorOf(listGroups(send, course))).toMatchObject({ kind: 'unauthorized' })
    expect(onUnauthorized).toHaveBeenCalledTimes(1)
  })
})

describe('errors', () => {
  it.each([
    [400, 'whatever', 'badRequest', 'Zahtev nije ispravan.'],
    [403, 'forbidden', 'forbidden', 'Nemaš dozvolu za ovu radnju.'],
    [404, 'Course not found.', 'notFound', 'Kurs ili grupa nisu dostupni.'],
    [409, 'Student is already a member of this group.', 'conflict', 'Student je već član ove grupe.'],
    [422, 'User is not an active student in this course.', 'validation', 'Korisnik nije aktivan student ovog kursa.'],
    [500, 'NullReferenceException at GroupService line 42', 'unknown', 'Zahtev nije uspeo. Pokušaj ponovo.'],
  ])('HTTP %i becomes a safe %s message', async (status, detail, kind, message) => {
    serve(() => problem(status, detail))

    const error = await errorOf(listGroups(send, course))

    expect(error).toMatchObject({ kind, message, status })
  })

  it('shows a specific validation message when a group name exceeds 100 characters', async () => {
    serve(() => problem(422, 'Group name cannot exceed 100 characters.'))

    const error = await errorOf(createGroup(send, course, 'A'.repeat(101)))

    expect(error).toEqual({
      kind: 'validation',
      message: 'Naziv grupe ne sme biti duži od 100 znakova.',
      reason: null,
      status: 422,
    })
  })

  it('does not use the group name length message under an unexpected status', async () => {
    serve(() => problem(500, 'Group name cannot exceed 100 characters.'))

    const error = await errorOf(createGroup(send, course, 'A'.repeat(101)))

    expect(error).toEqual({
      kind: 'unknown',
      message: 'Zahtev nije uspeo. Pokušaj ponovo.',
      reason: null,
      status: 500,
    })
  })

  it('never shows an unknown server text, even inside a known status', async () => {
    serve(() => problem(409, '<img src=x onerror=alert(1)> internal state'))

    const error = await errorOf(listGroups(send, course))

    expect(error).toMatchObject({ kind: 'conflict', message: 'Izmena nije moguća u trenutnom stanju.' })
  })

  it.each([
    ['Course is archived.', 'courseArchived'],
    ['Group is archived.', 'groupArchived'],
    ['Group member not found.', 'memberNotFound'],
  ])('recognizes the server reason "%s"', async (detail, reason) => {
    serve(() => problem(detail === 'Group member not found.' ? 404 : 409, detail))

    expect(await errorOf(removeMember(send, course, group, student))).toMatchObject({ reason })
  })

  it('does not accept a special reason under an unexpected status', async () => {
    serve(() => problem(500, 'Group member not found.'))

    expect(await errorOf(removeMember(send, course, group, student))).toMatchObject({
      kind: 'unknown', reason: null, message: 'Zahtev nije uspeo. Pokušaj ponovo.',
    })
  })

  it('turns an unreachable API into a network error', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => { throw new TypeError('Failed to fetch') }))

    expect(await errorOf(listCourses(send))).toMatchObject({ kind: 'network', message: 'API nije dostupan. Pokušaj ponovo.' })
  })

  it('never passes a raw exception message through', async () => {
    const failing: Send = async () => { throw new Error('connection string Host=db;Password=x') }

    const error = await errorOf(listGroups(failing, course))

    expect(error).toMatchObject({ kind: 'network', status: 0 })
    expect(error?.message).not.toContain('Password')
  })
})

describe('account id input', () => {
  it.each([
    [student, true],
    [student.toUpperCase(), true],
    ['00000000-0000-0000-0000-000000000000', false],
    ['student-a', false],
    [` ${student}`, false],
    ['', false],
  ])('%j is an account id: %s', (value, expected) => {
    expect(isAccountId(value)).toBe(expected)
  })
})