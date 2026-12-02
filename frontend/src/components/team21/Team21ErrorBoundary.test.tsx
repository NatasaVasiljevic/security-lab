import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import Team21ErrorBoundary from './Team21ErrorBoundary'

// BL-M2-04: an unexpected render failure stays inside the Team 21 workspace. The failing component
// below is a test double; its exception exists only in this test.

const SECRET = 'Npgsql: Host=db;Password=synthetic-render-secret'
let crash = false

function Fragile() {
  const [loaded, setLoaded] = useState('')
  if (crash && loaded) throw new Error(SECRET)
  return (
    <div>
      {/* Every click changes the state, so the second one always renders again */}
      <button type="button" onClick={() => setLoaded(current => `${current || 'Zaštićen podatak 42'}.`)}>Učitaj</button>
      <p>{loaded || 'Prazno'}</p>
    </div>
  )
}

function Screen({ user }: { user: string }) {
  return (
    <>
      <Team21ErrorBoundary key={user}>
        <Fragile />
      </Team21ErrorBoundary>
      <p>Drugi panel</p>
    </>
  )
}

beforeEach(() => {
  crash = false
  // React reports a caught render error on the console; the test checks the screen instead
  vi.spyOn(console, 'error').mockImplementation(() => {})
})

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
})

function failAfterLoading() {
  fireEvent.click(screen.getByRole('button', { name: 'Učitaj' }))
  crash = true
  fireEvent.click(screen.getByRole('button', { name: 'Učitaj' }))
}

it('shows a fixed accessible fallback and keeps the sibling panel', () => {
  render(<Screen user="u1" />)
  expect(screen.getByText('Prazno')).toBeTruthy()

  failAfterLoading()

  const alert = screen.getByRole('alert')
  expect(alert.textContent).toContain('Prikaz nije uspeo zbog neočekivane greške.')
  expect(screen.getByText('Drugi panel')).toBeTruthy()
  expect(document.body.textContent).not.toContain('synthetic-render-secret')
  expect(document.body.textContent).not.toContain('Zaštićen podatak 42')
})

it('starts again from empty state on reset, without the data that was on screen', () => {
  render(<Screen user="u1" />)
  failAfterLoading()
  crash = false

  fireEvent.click(screen.getByRole('button', { name: 'Učitaj ponovo' }))

  expect(screen.queryByRole('alert')).toBeNull()
  expect(screen.getByText('Prazno')).toBeTruthy()
  expect(screen.queryByText('Zaštićen podatak 42')).toBeNull()
})

it('does not carry a failed state over to another user', () => {
  const { rerender } = render(<Screen user="u1" />)
  failAfterLoading()
  crash = false

  rerender(<Screen user="u2" />)

  expect(screen.queryByRole('alert')).toBeNull()
  expect(screen.getByText('Prazno')).toBeTruthy()
})

it('renders its children untouched when nothing fails', () => {
  render(<Screen user="u1" />)

  expect(screen.queryByRole('alert')).toBeNull()
  expect(screen.getByRole('button', { name: 'Učitaj' })).toBeTruthy()
})
