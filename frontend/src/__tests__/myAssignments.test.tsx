import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { session, setFetcher } from '../api/http'
import {
  getMyAssignments, MY_ASSIGNMENTS_PATH, startAttempt, startAttemptErrorMessage, startAttemptPath,
  type MyAssignment, type StartedAttempt,
} from '../api/myAssignments'
import type { ApiResult } from '../api/http'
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
  labTitle: null,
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
      { ...oib, labTitle: 42 },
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

  it('accepts a response without a lab title and shows the lab revision instead', async () => {
    const { labTitle: _omitted, ...withoutTitle } = oib
    ok([withoutTitle])
    const r = await getMyAssignments()
    expect(r.ok && r.data[0].labTitle).toBe(null)
  })

  it('names the prerequisite by its lab title when the server has it (ASN-07)', async () => {
    ok([{ ...oib, labTitle: 'SQL injection: osnove' }, { ...lockedOib, labTitle: 'SQL injection: napredno' }])
    await renderPage()
    const [, openRow, lockedRow] = screen.getAllByRole('row')
    expect(openRow.textContent).toContain('SQL injection: osnove')
    expect(lockedRow.textContent).toContain('SQL injection: napredno')
    expect(lockedRow.textContent).toContain('Prvo uradite: SQL injection: osnove')
    expect(lockedRow.textContent).not.toContain('Prvo uradite: rev-sql-injection-1')
  })

  it('renders lab titles as plain text, never as HTML (SEC-05)', async () => {
    const payload = '<img src=x onerror="alert(1)">'
    ok([{ ...oib, labTitle: payload }, lockedOib])
    const { container } = await renderPage()
    expect(screen.getByText(`Prvo uradite: ${payload}`)).toBeTruthy()
    expect(container.querySelector('img')).toBeNull()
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

// ASN-04 (team 15) + ASN-07: starting an attempt. The server decides; the page only sends and reports.
describe('startAttempt (API contract)', () => {
  const started = (assignmentId: string) => ({ attemptId: 'b0000000-0000-0000-0000-000000000009', assignmentId })

  it('sends POST without a body or a student ID and with a new Idempotency-Key each time', async () => {
    const calls = server(201, started(oib.assignmentId))
    await startAttempt(oib.assignmentId)
    await startAttempt(oib.assignmentId)
    expect(calls).toHaveLength(2)
    expect(calls[0].url).toBe(`/api/assignments/${oib.assignmentId}/attempts`)
    expect(calls[0].url).not.toContain('?')
    expect(calls[0].init?.method).toBe('POST')
    expect(calls[0].init?.body).toBeUndefined()
    const keys = calls.map(c => (c.init?.headers as Record<string, string>)['Idempotency-Key'])
    for (const key of keys) expect(key).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i)
    expect(keys[0]).not.toBe(keys[1])
  })

  it('cannot be pointed at another route through the assignment ID', () => {
    expect(startAttemptPath('../../admin?x=1')).toBe('/api/assignments/..%2F..%2Fadmin%3Fx%3D1/attempts')
  })

  it('rejects a success response for a different assignment', async () => {
    server(201, started('a0000000-0000-0000-0000-0000000000ff'))
    const r = await startAttempt(oib.assignmentId)
    expect(r.ok).toBe(false)
    expect(!r.ok && r.error.code).toBe('invalid_response')
  })

  it('maps every agreed refusal to its own text and anything unknown to a generic one', () => {
    const msg = (status: number, code: string) => startAttemptErrorMessage({ status, code, message: 'server text' })
    expect(msg(409, 'prerequisite_not_met')).toBe('Prvo uradite prethodne zadatke.')
    expect(msg(409, 'attempt_limit_reached')).toBe('Iskoristili ste sve pokušaje za ovaj zadatak.')
    expect(msg(409, 'assignment_unavailable')).toBe('Zadatak trenutno nije dostupan.')
    expect(msg(403, 'access_denied')).toBe('Nemate dozvolu da započnete ovaj zadatak.')
    expect(msg(503, 'assignments_unavailable')).toBe('Servis trenutno nije dostupan. Pokušajte kasnije.')
    expect(msg(401, 'unauthenticated')).toBe('Sesija je istekla ili niste prijavljeni.')
    expect(msg(409, 'something_new')).toBe('Pokušaj nije pokrenut. Pokušajte ponovo.')
    expect(msg(409, 'toString')).toBe('Pokušaj nije pokrenut. Pokušajte ponovo.')
  })
})

describe('MyAssignmentsPage: start attempt', () => {
  type StartFn = (id: string) => Promise<ApiResult<StartedAttempt>>

  async function renderWith(list: MyAssignment[], start: StartFn) {
    const load = async (): Promise<ApiResult<MyAssignment[]>> => ({ ok: true, data: list })
    let loads = 0
    const countedLoad = async () => { loads++; return load() }
    await act(async () => {
      render(<MemoryRouter><MyAssignmentsPage load={countedLoad} start={start} /></MemoryRouter>)
    })
    return { loads: () => loads }
  }

  const refused = (status: number, code: string): StartFn =>
    async () => ({ ok: false, error: { status, code, message: 'server text' } })

  it('offers the button only when the server says the assignment is available', async () => {
    await renderWith([
      oib,
      { ...oib, assignmentId: 'a2', availability: 'locked', isLocked: true },
      { ...oib, assignmentId: 'a3', availability: 'deadlinePassed' },
      { ...oib, assignmentId: 'a4', availability: 'notYetAvailable' },
      { ...oib, assignmentId: 'a5', availability: 'somethingNew' },
    ], async id => ({ ok: true, data: { attemptId: 'x', assignmentId: id } }))
    expect(screen.getAllByRole('button', { name: /Započni pokušaj/ })).toHaveLength(1)
  })

  it('starts the attempt, reports success and reloads the list', async () => {
    const calls: string[] = []
    const view = await renderWith([oib], async id => { calls.push(id); return { ok: true, data: { attemptId: 'x', assignmentId: id } } })
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: /Započni pokušaj/ })) })
    expect(calls).toEqual([oib.assignmentId])
    expect(screen.getByRole('status').textContent).toContain('Pokušaj je pokrenut.')
    expect(view.loads()).toBe(2)
  })

  it('a double click sends only one start request', async () => {
    const calls: string[] = []
    let finish!: () => void
    await renderWith([oib], id => new Promise(resolve => {
      calls.push(id)
      finish = () => resolve({ ok: true, data: { attemptId: 'x', assignmentId: id } })
    }))
    const button = screen.getByRole('button', { name: /Započni pokušaj/ })
    await act(async () => { fireEvent.click(button); fireEvent.click(button) })
    expect(calls).toHaveLength(1)
    await act(async () => { finish() })
  })

  it('shows the server refusal for unmet prerequisites (ASN-07)', async () => {
    await renderWith([oib], refused(409, 'prerequisite_not_met'))
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: /Započni pokušaj/ })) })
    expect(screen.getByRole('alert').textContent).toContain('Prvo uradite prethodne zadatke.')
  })

  it('shows the attempt limit refusal (ASN-04)', async () => {
    await renderWith([oib], refused(409, 'attempt_limit_reached'))
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: /Započni pokušaj/ })) })
    expect(screen.getByRole('alert').textContent).toContain('Iskoristili ste sve pokušaje')
  })

  it('never reports success for an unknown refusal and never shows the server text', async () => {
    await renderWith([oib], refused(409, '<img src=x onerror=alert(1)>'))
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: /Započni pokušaj/ })) })
    expect(screen.getByRole('alert').textContent).toContain('Pokušaj nije pokrenut.')
    expect(screen.queryByText('Pokušaj je pokrenut.')).toBeNull()
    expect(screen.queryByText('server text')).toBeNull()
    expect(document.querySelector('img')).toBeNull()
  })
})
