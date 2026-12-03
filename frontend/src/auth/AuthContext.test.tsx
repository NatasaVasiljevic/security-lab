import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { setFetcher } from '../api/http'
import { AuthProvider, useAuth } from './AuthContext'

afterEach(() => {
  cleanup()
  setFetcher((input, init) => fetch(input, init))
  vi.unstubAllGlobals()
})

describe('AuthProvider', () => {
  it('surfaces an initial session-check failure', async () => {
    setFetcher(async () => Response.json({ message: 'unavailable' }, { status: 503 }))
    vi.stubGlobal('fetch', vi.fn(async () => Response.json({ token: 'csrf-token' })))

    render(<AuthProvider>
      <SessionStatus />
    </AuthProvider>)

    expect((await screen.findByRole('alert')).textContent).toContain(
      'Session check failed because the authentication service is unavailable.'
    )
    expect(screen.getByTestId('auth-state').textContent).toBe('unauthenticated')
  })

  it('keeps the user authenticated when logout returns an error', async () => {
    setFetcher(async (_input, init) => init?.method === 'POST'
      ? Response.json({ message: 'unavailable' }, { status: 503 })
      : Response.json({ userId: 'user-1', level: 'Active' }))
    vi.stubGlobal('fetch', vi.fn(async () => Response.json({ token: 'csrf-token' })))

    render(<AuthProvider>
      <LogoutProbe />
    </AuthProvider>)

    await screen.findByText('authenticated')
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Log out' })) })

    expect(screen.getByTestId('auth-state').textContent).toBe('authenticated')
    expect(screen.getByRole('alert').textContent).toContain('unavailable')
  })
})

describe('useAuth outside AuthProvider', () => {
  it('returns a safe unauthenticated context with failed actions', async () => {
    let refreshResult: Awaited<ReturnType<ReturnType<typeof useAuth>['refreshUser']>> | undefined
    function Probe() {
      const auth = useAuth()
      return <>
        <span data-testid="auth-state">{auth.isAuthenticated ? 'authenticated' : 'unauthenticated'}</span>
        <button onClick={async () => { refreshResult = await auth.refreshUser() }}>Refresh</button>
      </>
    }

    render(<Probe />)
    expect(screen.getByTestId('auth-state').textContent).toBe('unauthenticated')
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Refresh' })) })

    expect(refreshResult).toMatchObject({ ok: false, error: { code: 'auth_context_unavailable' } })
  })
})

function SessionStatus() {
  const { isAuthenticated, initializationError } = useAuth()
  return <>
    <span data-testid="auth-state">{isAuthenticated ? 'authenticated' : 'unauthenticated'}</span>
    {initializationError && <p role="alert">{initializationError}</p>}
  </>
}

function LogoutProbe() {
  const { isAuthenticated, logout } = useAuth()
  const [error, setError] = useState('')

  return <>
    <span data-testid="auth-state">{isAuthenticated ? 'authenticated' : 'unauthenticated'}</span>
    <button onClick={async () => {
      const result = await logout()
      if (!result.ok) setError(result.error.message)
    }}>Log out</button>
    {error && <p role="alert">{error}</p>}
  </>
}
