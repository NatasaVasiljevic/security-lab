import { afterEach, describe, expect, it } from 'vitest'
import { setFetcher } from '../api/http'
import { getCurrentUser, login, logout } from './authApi'

afterEach(() => {
  setFetcher((input, init) => fetch(input, init))
})

describe('authApi', () => {
  it('returns the current user for a successful session check', async () => {
    setFetcher(async () => Response.json({ userId: 'user-1', level: 'Active' }))

    await expect(getCurrentUser()).resolves.toEqual({
      ok: true,
      data: { userId: 'user-1', level: 'Active' }
    })
  })

  it('maps an unauthenticated session check to a successful null result', async () => {
    setFetcher(async () => new Response(null, { status: 401 }))

    await expect(getCurrentUser()).resolves.toEqual({ ok: true, data: null })
  })

  it('preserves server errors from a session check', async () => {
    setFetcher(async () => Response.json(
      { code: 'auth_unavailable', message: 'Authentication unavailable.' },
      { status: 503 }
    ))

    await expect(getCurrentUser()).resolves.toEqual({
      ok: false,
      error: { status: 503, code: 'auth_unavailable', message: 'Authentication unavailable.' }
    })
  })

  it('returns network failures as structured errors', async () => {
    setFetcher(async () => { throw new TypeError('network failure') })

    await expect(getCurrentUser()).resolves.toEqual({
      ok: false,
      error: { status: 0, code: 'network_error', message: 'Server nije dostupan. Proverite vezu.' }
    })
  })

  it('returns success for login and logout responses', async () => {
    setFetcher(async input => input.endsWith('/login')
      ? Response.json({ userId: 'user-1', mfaRequired: false })
      : new Response(null, { status: 204 }))

    await expect(login('user@example.com', 'password')).resolves.toEqual({ ok: true })
    await expect(logout()).resolves.toEqual({ ok: true })
  })

  it('preserves failed login and logout responses', async () => {
    setFetcher(async input => Response.json(
      { code: 'auth_failed', message: 'Authentication failed.' },
      { status: input.endsWith('/login') ? 401 : 500 }
    ))

    await expect(login('user@example.com', 'password')).resolves.toEqual({
      ok: false,
      error: { status: 401, code: 'auth_failed', message: 'Authentication failed.' }
    })
    await expect(logout()).resolves.toEqual({
      ok: false,
      error: { status: 500, code: 'auth_failed', message: 'Authentication failed.' }
    })
  })
})
