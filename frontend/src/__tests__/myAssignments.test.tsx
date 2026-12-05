import { act, cleanup, render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { session, setFetcher } from '../api/http'
import { getMyAssignments, MY_ASSIGNMENTS_PATH, type MyAssignment } from '../api/myAssignments'
import MyAssignmentsPage from '../pages/MyAssignmentsPage'

// ASN-02 (team 16): frontend for GET /api/me/assignments.

const oib: MyAssignment = {
  assignmentId: 'a0000000-0000-0000-0000-000000000001',
  courseId: 'course-oib',
  publishedLabRevisionId: 'rev-sql-injection-1',
  availableFromUtc: null,
  dueAtUtc: '2027-01-31T22:59:00+00:00',
  maxAttempts: 3,
  isLocked: false,
  missingAssignmentIds: [],
  availability: 'available',
  courseName: 'Osnove informacione bezbednosti',
}
const security: MyAssignment = {
  ...oib,
  assignmentId: 'a0000000-0000-0000-0000-000000000002',
  courseId: 'course-security',
  courseName: 'Bezbednost veb aplikacija',
  publishedLabRevisionId: 'rev-xss-1',
  availableFromUtc: '2026-11-01T08:00:00+00:00',
  maxAttempts: 2,
}
// ASN-07: locked until the OIB assignment above is done.
const lockedOib: MyAssignment = {
  ...oib,
  assignmentId: 'a0000000-0000-0000-0000-000000000004',
  publishedLabRevisionId: 'rev-sql-injection-2',
  isLocked: true,
  missingAssignmentIds: [oib.assignmentId],
  availability: 'locked',
}

type Call = { url: string; init?: RequestInit }
function server(status: number, body: unknown) {
  const calls: Call[] = []
  setFetcher(async (url, init) => {
    calls.push({ url, init })
    return new Response(JSON.stringify(body), { status })
  })
  return calls
}
const ok = (assignments: unknown[]) => server(200, { assignments, correlationId: 'c1' })

async function renderPage() {
  let view!: ReturnType<typeof render>
  await act(async () => {
    view = render(<MemoryRouter><MyAssignmentsPage /></MemoryRouter>)
  })
  return view
}

beforeEach(() => session.set(null))
afterEach(cleanup)

describe('getMyAssignments (API contract)', () => {
  it('sends GET to /api/me/assignments without a body or a student ID', async () => {
    const calls = ok([oib])
    await getMyAssignments()
    expect(calls).toHaveLength(1)
    expect(calls[0].url).toBe(MY_ASSIGNMENTS_PATH)
    expect(calls[0].url).not.toContain('?')
    expect(calls[0].init?.method).toBe('GET')
    expect(calls[0].init?.body).toBeUndefined()
  })

  it('keeps only the documented fields', async () => {
    ok([{ ...oib, allowStartAfterDeadline: true, internalNote: 'x' }])
    const r = await getMyAssignments()
    expect(r.ok && r.data[0]).toEqual(oib)
  })

  it('rejects a response with the wrong shape', async () => {
    ok([{ ...oib, maxAttempts: '3' }])
    const r = await getMyAssignments()
    expect(r.ok).toBe(false)
    expect(!r.ok && r.error.code).toBe('invalid_response')
  })

  it('rejects a response without a valid lock status', async () => {
    for (const bad of [
      { ...oib, isLocked: 'false' },
      { ...oib, isLocked: undefined },
      { ...oib, missingAssignmentIds: 'a1' },
      { ...oib, missingAssignmentIds: [1] },
      { ...oib, availability: undefined },
      { ...oib, availability: 1 },
      { ...oib, courseName: undefined },
      { ...oib, courseName: 42 },
    ]) {
      ok([bad])
      const r = await getMyAssignments()
      expect(r.ok).toBe(false)
    }
  })
})

describe('MyAssignmentsPage', () => {
  it('shows every assignment returned by the server', async () => {
    ok([oib, security])
    await renderPage()
    const rows = screen.getAllByRole('row')
    expect(rows).toHaveLength(3) // header + 2
    expect(screen.getByText('Osnove informacione bezbednosti')).toBeTruthy()
    expect(screen.getByText('Bezbednost veb aplikacija')).toBeTruthy()
    expect(screen.queryByText('course-oib')).toBeNull()
    expect(screen.getByText('rev-xss-1')).toBeTruthy()
    expect(screen.getByText('Odmah')).toBeTruthy()
  })

  it('shows a neutral text instead of the course ID when the name is not available', async () => {
    ok([{ ...oib, courseName: null }])
    const { container } = await renderPage()
    expect(screen.getByText('Naziv kursa nije dostupan')).toBeTruthy()
    expect(container.textContent).not.toContain('course-oib')
  })

  it('shows a message when the student has no assignments', async () => {
    ok([])
    await renderPage()
    expect(screen.getByText('Trenutno nemate dodeljenih zadataka.')).toBeTruthy()
    expect(screen.queryByRole('table')).toBeNull()
  })

  it('401 asks the user to log in again and shows no data', async () => {
    server(401, { error: 'unauthenticated', correlationId: 'c1' })
    await renderPage()
    expect(screen.getByRole('alert').textContent).toContain('Sesija je istekla ili niste prijavljeni.')
    expect(screen.getByRole('link', { name: 'Prijavite se ponovo' }).getAttribute('href')).toBe('/login')
    expect(screen.queryByRole('table')).toBeNull()
  })

  it('403 shows a denial and no data', async () => {
    server(403, {})
    await renderPage()
    expect(screen.getByRole('alert').textContent).toContain('Nemate dozvolu za ovu radnju.')
    expect(screen.queryByRole('table')).toBeNull()
  })

  it('503 shows an error and no data', async () => {
    server(503, { error: 'service_unavailable', correlationId: 'c1' })
    await renderPage()
    expect(screen.getByRole('alert').textContent).toContain('Došlo je do greške.')
    expect(screen.queryByRole('table')).toBeNull()
    expect(screen.queryByText('Trenutno nemate dodeljenih zadataka.')).toBeNull()
  })

  it('network failure shows an error instead of an empty list', async () => {
    setFetcher(async () => { throw new TypeError('offline') })
    await renderPage()
    expect(screen.getByRole('alert').textContent).toContain('Server nije dostupan.')
    expect(screen.queryByText('Trenutno nemate dodeljenih zadataka.')).toBeNull()
  })

  it('renders server text as plain text, never as HTML (SEC-05)', async () => {
    const payload = '<img src=x onerror="alert(1)"><script>alert(2)</script>'
    ok([{ ...oib, courseName: payload }])
    const { container } = await renderPage()
    expect(screen.getByText(payload)).toBeTruthy()
    expect(container.querySelector('img')).toBeNull()
    expect(container.querySelector('script')).toBeNull()
  })

  it('shows the lock status computed by the server (ASN-07)', async () => {
    ok([oib, lockedOib])
    await renderPage()
    const [, openRow, lockedRow] = screen.getAllByRole('row')
    expect(openRow.textContent).toContain('Dostupno')
    expect(lockedRow.textContent).toContain('Zaključano')
    expect(lockedRow.textContent).toContain('Prvo uradite: rev-sql-injection-1')
  })

  it('shows the basic reason computed by the server (ASN-10)', async () => {
    ok([
      { ...oib, assignmentId: 'a1', availability: 'notYetAvailable' },
      { ...oib, assignmentId: 'a2', availability: 'deadlinePassed' },
      { ...oib, assignmentId: 'a3', availability: 'archived' },
    ])
    await renderPage()
    const [, notYet, passed, archived] = screen.getAllByRole('row')
    expect(notYet.textContent).toContain('Još nije dostupno')
    expect(passed.textContent).toContain('Rok je istekao')
    expect(archived.textContent).toContain('Arhivirano')
  })

  it('shows an unknown availability as unavailable, never as available', async () => {
    ok([{ ...oib, availability: 'somethingNew' }, { ...oib, assignmentId: 'a2', availability: 'toString' }])
    await renderPage()
    const [, first, second] = screen.getAllByRole('row')
    for (const row of [first, second]) {
      expect(row.textContent).toContain('Nije dostupno')
      expect(row.textContent).not.toContain('Dostupno')
    }
  })

  it('takes availability from the server, not from the browser clock (OPS-09)', async () => {
    ok([{ ...oib, dueAtUtc: '2000-01-01T00:00:00+00:00', availability: 'available' }])
    await renderPage()
    const [, row] = screen.getAllByRole('row')
    expect(row.textContent).toContain('Dostupno')
    expect(row.textContent).not.toContain('Rok je istekao')
  })

  it('names prerequisites only when the server says the assignment is locked', async () => {
    ok([oib, { ...lockedOib, availability: 'deadlinePassed' }])
    await renderPage()
    const [, , row] = screen.getAllByRole('row')
    expect(row.textContent).toContain('Rok je istekao')
    expect(row.textContent).not.toContain('Prvo uradite')
  })

  it('never shows a prerequisite that is not in the student list', async () => {
    const hiddenId = 'a0000000-0000-0000-0000-0000000000ff'
    ok([{ ...lockedOib, missingAssignmentIds: [hiddenId] }])
    const { container } = await renderPage()
    expect(screen.getByText('Zaključano')).toBeTruthy()
    expect(container.textContent).not.toContain(hiddenId)
    expect(container.textContent).not.toContain('Prvo uradite')
  })

  it('renders prerequisite names as plain text, never as HTML (SEC-05)', async () => {
    const payload = '<img src=x onerror="alert(1)">'
    ok([{ ...oib, publishedLabRevisionId: payload }, lockedOib])
    const { container } = await renderPage()
    expect(screen.getByText(`Prvo uradite: ${payload}`)).toBeTruthy()
    expect(container.querySelector('img')).toBeNull()
  })

  it('shows the deadline with a time zone label', async () => {
    ok([oib])
    await renderPage()
    const dueCell = screen.getAllByRole('cell')[3]
    expect(dueCell.textContent).toMatch(/2027/)
    expect(dueCell.textContent).toMatch(/GMT|UTC|CES?T|[+-]\d/)
  })
})
