import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createAccount } from '../api/accounts'
import { CSRF_COOKIE, CSRF_HEADER, CSRF_TOKEN_URL } from '../auth/csrf'

// IDN-01: POST /api/admin/accounts. Every server answer maps to exactly one outcome; the password never leaves the body.

type Call = { url: string; init?: RequestInit }

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

let calls: Call[]

function serve(response: () => Response) {
  vi.stubGlobal('fetch', vi.fn(async (url: RequestInfo | URL, init?: RequestInit) => {
    const call = { url: String(url), init }
    calls.push(call)
    if (call.url === CSRF_TOKEN_URL) return json(200, { token: 'fresh-token' })
    return response()
  }))
}

const apiCalls = () => calls.filter(c => c.url !== CSRF_TOKEN_URL)

beforeEach(() => {
  calls = []
  // jsdom refuses __Host- cookies on plain http, so the cookie string is stubbed (as in csrf.test.ts).
  Object.defineProperty(document, 'cookie', {
    configurable: true,
    get: () => `${CSRF_COOKIE}=cookie-token`,
  })
})

afterEach(() => {
  delete (document as { cookie?: string }).cookie
  vi.unstubAllGlobals()
})

describe('createAccount', () => {
  it('201 vraca created sa id-jem naloga', async () => {
    serve(() => json(201, { id: 'a1b2', correlationId: 'c-1' }))

    const outcome = await createAccount('novi@example.com', 'Str0ng-Password!2026')

    expect(outcome).toEqual({ kind: 'created', id: 'a1b2', correlationId: 'c-1' })
  })

  it('salje POST sa CSRF zaglavljem na admin rutu', async () => {
    serve(() => json(201, { id: 'a1b2' }))

    await createAccount('novi@example.com', 'Str0ng-Password!2026')

    const call = apiCalls()[0]
    expect(call.url).toBe('/api/admin/accounts')
    expect(call.init?.method).toBe('POST')
    expect(new Headers(call.init?.headers).get(CSRF_HEADER)).toBe('cookie-token')
  })

  it('201 bez id-ja je greska, ne uspeh', async () => {
    serve(() => json(201, {}))

    expect(await createAccount('novi@example.com', 'Str0ng-Password!2026')).toEqual({ kind: 'error' })
  })

  it.each([
    [400, { errors: ['Lozinka je obavezna.'] }, { kind: 'invalid', errors: ['Lozinka je obavezna.'], correlationId: undefined }],
    [401, {}, { kind: 'unauthenticated', correlationId: undefined }],
    [403, {}, { kind: 'forbidden', correlationId: undefined }],
    [409, { correlationId: 'c-2' }, { kind: 'taken', correlationId: 'c-2' }],
    [503, { correlationId: 'c-3' }, { kind: 'unavailable', correlationId: 'c-3' }],
    [500, {}, { kind: 'error' }],
  ])('status %i se mapira na tacno jedan ishod', async (status, body, expected) => {
    serve(() => json(status, body))

    expect(await createAccount('novi@example.com', 'Str0ng-Password!2026')).toEqual(expected)
  })

  it('429 vraca throttled sa vremenom iz Retry-After', async () => {
    serve(() => new Response(JSON.stringify({ code: 'rate_limited' }), {
      status: 429,
      headers: { 'Content-Type': 'application/json', 'Retry-After': '42' },
    }))

    expect(await createAccount('novi@example.com', 'Str0ng-Password!2026'))
      .toEqual({ kind: 'throttled', retryAfterSeconds: 42 })
  })

  it('429 bez Retry-After koristi podrazumevano vreme', async () => {
    serve(() => json(429, { code: 'rate_limited' }))

    expect(await createAccount('novi@example.com', 'Str0ng-Password!2026'))
      .toEqual({ kind: 'throttled', retryAfterSeconds: 60 })
  })

  it('mrezna greska vraca error', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => { throw new TypeError('network down') }))

    expect(await createAccount('novi@example.com', 'Str0ng-Password!2026')).toEqual({ kind: 'error' })
  })
})