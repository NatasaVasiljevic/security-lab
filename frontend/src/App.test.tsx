import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { MemoryRouter } from 'react-router-dom'
import { setFetcher } from './api/http'
import App from './App'

afterEach(() => {
  cleanup()
  setFetcher((input, init) => fetch(input, init))
  vi.unstubAllGlobals()
})

describe('login route auth results', () => {
  it('does not navigate when the session refresh fails after login', async () => {
    let sessionChecks = 0
    setFetcher(async input => {
      if (String(input) === '/api/auth/me') {
        sessionChecks++
        return new Response(null, { status: sessionChecks === 1 ? 401 : 503 })
      }
      return new Response(null, { status: 404 })
    })
    vi.stubGlobal('fetch', vi.fn(async input => {
      if (String(input) === '/api/auth/login') {
        return Response.json({ userId: 'user-1', mfaRequired: false })
      }
      return Response.json({ token: 'csrf-token' })
    }))

    render(<MemoryRouter initialEntries={[{ pathname: '/login', state: { from: '/access-demo' } }]}>
      <App />
    </MemoryRouter>)

    fireEvent.change(await screen.findByLabelText('E-mail:'), { target: { value: 'user@example.com' } })
    fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'password' } })
    fireEvent.click(screen.getByRole('button', { name: 'Log in' }))

    expect((await screen.findByRole('alert')).textContent).toContain(
      'Login succeeded, but the session could not be verified. Please try again.'
    )
    expect(screen.getByLabelText('Password:')).toBeTruthy()
  })

  it('reports a failed logout when restarting an MFA-enrollment sign-in', async () => {
    setFetcher(async (_input, init) => init?.method === 'POST'
      ? Response.json({ message: 'unavailable' }, { status: 503 })
      : new Response(null, { status: 401 }))
    vi.stubGlobal('fetch', vi.fn(async input => {
      if (String(input) === '/api/auth/login') {
        return Response.json({
          userId: 'user-1',
          mfaRequired: true,
          mfaEnrollmentRequired: true
        })
      }
      return Response.json({ token: 'csrf-token' })
    }))

    render(<MemoryRouter initialEntries={['/login']}>
      <App />
    </MemoryRouter>)

    fireEvent.change(await screen.findByLabelText('E-mail:'), { target: { value: 'user@example.com' } })
    fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'password' } })
    fireEvent.click(screen.getByRole('button', { name: 'Log in' }))

    fireEvent.click(await screen.findByRole('button', { name: 'Start sign-in again' }))
    expect((await screen.findByRole('alert')).textContent).toContain(
      'Could not end the previous sign-in. Please try again.'
    )
    expect(screen.getByLabelText('Password:')).toBeTruthy()
  })
})
