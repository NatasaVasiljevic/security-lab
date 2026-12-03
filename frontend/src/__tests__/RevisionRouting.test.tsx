// REV-05: svaka revizija ima svoju stranicu /revisions/:revisionId, sa koje se odluka donosi direktno.
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import { MemoryRouter, useLocation } from 'react-router-dom'
import App from '../App'
import type { RevisionDetail } from '../api/revisions'

const me = { userId: '44444444-4444-4444-4444-444444444444', level: 'Active' }
const revision: RevisionDetail = {
  id: 'r1', labId: 'l1', labTitle: 'SQL injection – osnove', courseId: 'c1', courseName: 'OIB',
  status: 'InReview', revisionNumber: null, author: { id: 'a', displayName: 'autor@example.com' },
  submittedAt: '2026-11-02T10:00:00Z', updatedAt: '2026-11-02T10:00:00Z',
  contentHash: 'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad', rowVersion: '3',
  policy: { requiresSeparateApprover: true }, allowedActions: ['approve', 'return'],
  decisions: [{
    id: 'd1', type: 'Returned', actor: { id: me.userId, displayName: 'teacher@example.com' },
    at: '2026-11-01T10:00:00Z', comment: 'Zadatak 2 nema hint.', contentHash: 'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad', revisionNumber: null,
  }],
}

function LocationProbe() {
  const location = useLocation()
  return <output aria-label="Trenutna putanja">{location.pathname + location.search}</output>
}

function server(authenticated: boolean) {
  const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
    const url = String(input)
    const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status })
    if (url === '/api/auth/me') return json(authenticated ? 200 : 401, authenticated ? me : {})
    if (url === '/api/revisions/r1') return json(200, revision)
    if (url.startsWith('/api/revisions/pending-reviews')) return json(200, [revision])
    return json(404, { code: 'not_found' })
  })
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

function open(path: string) {
  render(<MemoryRouter initialEntries={[path]}><App /><LocationProbe /></MemoryRouter>)
}

afterEach(() => { cleanup(); vi.unstubAllGlobals() })

it('direktan link /revisions/:id otvara stranicu izmene sa panelom za odluku i istorijom', async () => {
  server(true)
  open('/revisions/r1')
  await screen.findByRole('heading', { name: 'SQL injection – osnove' })
  expect(screen.getByRole('group', { name: 'Odluka o reviziji' })).toBeTruthy()
  expect(screen.getByText('Odobri i objavi')).toBeTruthy()
  expect(screen.getByText('Vrati na doradu')).toBeTruthy()
  expect(screen.getByText('Zadatak 2 nema hint.')).toBeTruthy()
  expect(screen.getByText('(vi)')).toBeTruthy()
})

it('iz liste "Na čekanju" otvara stranicu revizije, a "Nazad" vraca na istu listu', async () => {
  server(true)
  open('/access-demo?tab=pending')
  fireEvent.click(await screen.findByLabelText('Otvori SQL injection – osnove'))
  await screen.findByRole('group', { name: 'Odluka o reviziji' })
  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe('/revisions/r1')
  fireEvent.click(screen.getByText('← Nazad'))
  await screen.findByText('Revizije na čekanju')
  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe('/access-demo?tab=pending')
})

it('stranica revizije trazi prijavu i ne ucitava reviziju bez sesije', async () => {
  const fetchMock = server(false)
  open('/revisions/r1')
  await screen.findByRole('heading', { name: 'Log in' })
  expect(fetchMock.mock.calls.some(([url]) => String(url) === '/api/revisions/r1')).toBe(false)
})