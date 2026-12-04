// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import { csrfFetch } from '../auth/csrf'
import CourseworkKt1 from './CourseworkKt1'

vi.mock('../auth/csrf', () => ({ csrfFetch: vi.fn() }))
afterEach(() => { cleanup(); vi.resetAllMocks() })

it.each([204, 503, 0])('reports whether logout was confirmed and clears private data (%i)', async status => {
  const send = vi.mocked(csrfFetch)
  send.mockResolvedValueOnce(Response.json({ persona: 'ana' }))
  send.mockResolvedValueOnce(Response.json({ id: 'draft', answer: 'Private fixture answer', version: 1 }))
  if (status === 0) send.mockRejectedValueOnce('offline')
  else send.mockResolvedValueOnce(new Response(null, { status }))
  render(<CourseworkKt1 />)
  fireEvent.click(screen.getByRole('button', { name: 'Sign in' }))
  await screen.findByText('ana', { selector: 'strong' })
  fireEvent.click(screen.getByRole('button', { name: 'Read attempt' }))
  await screen.findByDisplayValue('Private fixture answer')
  fireEvent.click(screen.getByRole('button', { name: 'Sign out' }))
  await screen.findByText(status === 204 ? 'Anonymous' : 'Sign-out not confirmed', { selector: 'strong' })
  expect(screen.queryByDisplayValue('Private fixture answer')).toBeNull()
  expect(screen.queryByText(/Private fixture answer/, { selector: 'pre' })).toBeNull()
})

it('clears the previous attempt when a reload receives an invalid response', async () => {
  const send = vi.mocked(csrfFetch)
  send.mockResolvedValueOnce(Response.json({ id: 'draft', answer: 'Private fixture answer', version: 1 }))
  send.mockResolvedValueOnce(new Response('invalid JSON'))
  render(<CourseworkKt1 />)
  fireEvent.click(screen.getByRole('button', { name: 'Read attempt' }))
  await screen.findByDisplayValue('Private fixture answer')
  fireEvent.click(screen.getByRole('button', { name: 'Read attempt' }))
  await screen.findByText(/API unavailable or returned an invalid response/)
  expect(screen.queryByDisplayValue('Private fixture answer')).toBeNull()
  expect(screen.queryByText(/Private fixture answer/, { selector: 'pre' })).toBeNull()
  expect((screen.getByRole('button', { name: 'Read attempt' }) as HTMLButtonElement).disabled).toBe(false)
})
