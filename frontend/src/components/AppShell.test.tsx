import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { setFetcher } from '../api/http'
import { AuthProvider } from '../auth/AuthContext'
import AppShell from './AppShell'

afterEach(() => {
  cleanup()
  setFetcher((input, init) => fetch(input, init))
  vi.unstubAllGlobals()
})

it('displays logout failure and keeps the session visible', async () => {
  setFetcher(async (_input, init) => init?.method === 'POST'
    ? Response.json({ message: 'unavailable' }, { status: 503 })
    : Response.json({ userId: 'user-1', level: 'Active' }))
  vi.stubGlobal('fetch', vi.fn(async () => Response.json({ token: 'csrf-token' })))

  render(<MemoryRouter>
    <AuthProvider>
      <Routes>
        <Route element={<AppShell />}>
          <Route index element={<p>Home</p>} />
        </Route>
      </Routes>
    </AuthProvider>
  </MemoryRouter>)

  const logoutButton = await screen.findByRole('button', { name: 'Log out' })
  fireEvent.click(logoutButton)

  expect((await screen.findByRole('alert')).textContent).toContain(
    'Log out failed. The session is still active.'
  )
  expect(screen.getByRole('button', { name: 'Log out' })).toBeTruthy()
})
