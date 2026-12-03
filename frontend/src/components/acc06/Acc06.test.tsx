import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { MemoryRouter } from 'react-router-dom'
import { AuthProvider, useAuth } from '../../auth/AuthContext'
import { CSRF_COOKIE, CSRF_HEADER, CSRF_TOKEN_URL } from '../../auth/csrf'
import Acc06 from './Acc06'

// ACC-06 screen with the real AuthProvider, apiFetch and csrfFetch. The global fetch plays the server.

type Call = { url: string; method: string; init?: RequestInit }
type Handler = (call: Call) => Response | Promise<Response>

const teacher = { userId: '00000000-0000-0000-0000-000000000001', level: 'Active' }
const active = course('21000000-0000-0000-0000-000000000001', 'OIB-2026', 'Active')
const other = course('21000000-0000-0000-0000-000000000002', 'WEB-2026', 'Active')
const archived = course('21000000-0000-0000-0000-000000000003', 'OIB-2025', 'Archived')
const groupA = { id: 'a0000000-0000-0000-0000-00000000000a', courseId: active.id, name: 'Grupa A', status: 'Active' }
const oldGroup = { id: 'a0000000-0000-0000-0000-00000000000b', courseId: active.id, name: 'Stara grupa', status: 'Archived' }
const student = '00000000-0000-0000-0000-00000000000a'
const newStudent = '00000000-0000-0000-0000-00000000000c'
const member = { id: 'm1', groupId: groupA.id, userId: student, joinedAt: '2026-11-30T10:00:00Z' }

function course(id: string, code: string, status: 'Active' | 'Archived') {
  return { id, code, name: code, description: '', status, createdAt: '2026-11-01T00:00:00Z', archivedAt: null }
}

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, detail: string) => json(status, { status, detail })

let calls: Call[]
let routes: Record<string, Handler>

function serve(extra: Record<string, Handler> = {}, me: Handler = () => json(200, teacher)) {
  routes = {
    'GET /api/auth/me': me,
    [`GET ${CSRF_TOKEN_URL}`]: () => json(200, { token: 'fresh-token' }),
    'POST /api/auth/logout': () => new Response(null, { status: 204 }),
    'GET /api/courses': () => json(200, [active, other, archived]),
    [`GET /api/courses/${active.id}/groups`]: () => json(200, [groupA, oldGroup]),
    [`GET /api/courses/${archived.id}/groups`]: () => json(200, [{ ...groupA, courseId: archived.id }]),
    [`GET /api/courses/${active.id}/groups/${groupA.id}/members`]: () => json(200, [member]),
    [`GET /api/courses/${active.id}/groups/${oldGroup.id}/members`]: () => json(200, []),
    [`GET /api/courses/${archived.id}/groups/${groupA.id}/members`]: () => json(200, [member]),
    ...extra,
  }
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const call = { url: String(input), method: (init?.method ?? 'GET').toUpperCase(), init }
    calls.push(call)
    const handler = routes[`${call.method} ${call.url}`]
    if (!handler) throw new Error(`Unexpected request: ${call.method} ${call.url}`)
    return handler(call)
  }))
}

function LogoutButton() {
  const { logout, user } = useAuth()
  return user ? <button type="button" onClick={() => void logout()}>Odjava</button> : null
}

function renderScreen() {
  render(
    <MemoryRouter>
      <AuthProvider>
        <Acc06 />
        <LogoutButton />
      </AuthProvider>
    </MemoryRouter>,
  )
}

function deferred() {
  let resolve!: (response: Response) => void
  const promise = new Promise<Response>(done => { resolve = done })
  return { promise, resolve }
}

const apiCalls = (method?: string) =>
  calls.filter(call => call.url.startsWith('/api/courses') && (!method || call.method === method))

async function chooseCourse(id: string) {
  fireEvent.change(await screen.findByRole('combobox', { name: 'Kurs' }), { target: { value: id } })
}

async function loadGroups() {
  fireEvent.click(screen.getByRole('button', { name: 'Učitaj grupe' }))
  await screen.findByRole('combobox', { name: 'Grupa' })
}

async function chooseGroup(id: string) {
  fireEvent.change(screen.getByRole('combobox', { name: 'Grupa' }), { target: { value: id } })
}

beforeEach(() => {
  calls = []
  Object.defineProperty(document, 'cookie', { configurable: true, get: () => `${CSRF_COOKIE}=cookie-token` })
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  Reflect.deleteProperty(document, 'cookie')
})

it('asks a signed-out visitor to sign in and requests no course data', async () => {
  serve({}, () => json(401, {}))
  renderScreen()

  expect(await screen.findByRole('link', { name: 'Prijavi se' })).toBeTruthy()
  expect(apiCalls()).toHaveLength(0)
})

it('lists the courses from ACC-01 and works with the session only, without a test identity', async () => {
  serve({
    [`POST /api/courses/${active.id}/groups/${groupA.id}/members`]: () =>
      json(201, { id: 'm2', groupId: groupA.id, userId: newStudent, joinedAt: '2026-11-30T11:00:00Z' }),
  })
  renderScreen()

  await chooseCourse(active.id)
  await loadGroups()
  await chooseGroup(groupA.id)
  await screen.findByText(student)

  fireEvent.change(screen.getByRole('textbox', { name: 'ID naloga studenta' }), { target: { value: newStudent } })
  fireEvent.click(screen.getByRole('button', { name: 'Dodaj člana' }))
  await screen.findByText(newStudent)

  const post = apiCalls('POST')[0]
  expect(JSON.parse(String(post.init?.body))).toEqual({ userId: newStudent })
  expect(new Headers(post.init?.headers).get(CSRF_HEADER)).toBe('cookie-token')
  for (const call of apiCalls()) {
    expect(new Headers(call.init?.headers).has('X-Test-User')).toBe(false)
    expect(call.init?.credentials).toBe('same-origin')
  }
})

it('creates a group with CSRF, selects it and preserves existing groups', async () => {
  const created = {
    id: 'a0000000-0000-0000-0000-00000000000c',
    courseId: active.id,
    name: 'Grupa C',
    status: 'Active',
  }
  serve({
    [`POST /api/courses/${active.id}/groups`]: () => json(201, created),
  })
  renderScreen()

  await chooseCourse(active.id)
  await loadGroups()

  fireEvent.change(screen.getByRole('textbox', { name: 'Naziv nove grupe' }), {
    target: { value: created.name },
  })
  fireEvent.click(screen.getByRole('button', { name: 'Kreiraj grupu' }))

  expect(await screen.findByText('Grupa je kreirana.')).toBeTruthy()

  const posts = apiCalls('POST')
  expect(posts).toHaveLength(1)
  expect(posts[0].url).toBe(`/api/courses/${active.id}/groups`)
  expect(JSON.parse(String(posts[0].init?.body))).toEqual({ name: created.name })
  expect(new Headers(posts[0].init?.headers).get(CSRF_HEADER)).toBe('cookie-token')

  const select = screen.getByRole('combobox', { name: 'Grupa' }) as HTMLSelectElement
  expect(select.value).toBe(created.id)
  expect(within(select).getByRole('option', { name: 'Grupa A · aktivna' })).toBeTruthy()
  expect(within(select).getByRole('option', { name: 'Stara grupa · arhivirana' })).toBeTruthy()
  expect(within(select).getByRole('option', { name: 'Grupa C · aktivna' })).toBeTruthy()
  expect((screen.getByRole('textbox', { name: 'Naziv nove grupe' }) as HTMLInputElement).value).toBe('')
  expect(screen.getByText('Grupa nema članova.')).toBeTruthy()
})

it('keeps the group form and existing groups when the server refuses a duplicate name', async () => {
  serve({
    [`POST /api/courses/${active.id}/groups`]: () =>
      problem(409, 'A group with this name already exists in the course.'),
  })
  renderScreen()

  await chooseCourse(active.id)
  await loadGroups()

  fireEvent.change(screen.getByRole('textbox', { name: 'Naziv nove grupe' }), {
    target: { value: groupA.name },
  })
  fireEvent.click(screen.getByRole('button', { name: 'Kreiraj grupu' }))

  expect(await screen.findByText('Grupa sa tim nazivom već postoji u kursu.')).toBeTruthy()
  expect(apiCalls('POST')).toHaveLength(1)
  expect((screen.getByRole('textbox', { name: 'Naziv nove grupe' }) as HTMLInputElement).value).toBe(groupA.name)

  const select = screen.getByRole('combobox', { name: 'Grupa' })
  expect(within(select).getAllByRole('option')).toHaveLength(3)
  expect(within(select).getByRole('option', { name: 'Grupa A · aktivna' })).toBeTruthy()
  expect(within(select).getByRole('option', { name: 'Stara grupa · arhivirana' })).toBeTruthy()
  expect((screen.getByRole('button', { name: 'Kreiraj grupu' }) as HTMLButtonElement).disabled).toBe(false)
  expect(screen.queryByText('Grupa je kreirana.')).toBeNull()
})

it('removes a member with CSRF and shows a success message', async () => {
  serve({
    [`DELETE /api/courses/${active.id}/groups/${groupA.id}/members/${student}`]: () =>
      new Response(null, { status: 204 }),
  })
  renderScreen()

  await chooseCourse(active.id)
  await loadGroups()
  await chooseGroup(groupA.id)
  await screen.findByText(student)

  fireEvent.click(screen.getByRole('button', { name: `Ukloni člana ${student}` }))

  expect(await screen.findByText('Član je uklonjen.')).toBeTruthy()
  expect(screen.queryByText(student)).toBeNull()
  expect(screen.getByText('Grupa nema članova.')).toBeTruthy()
  expect((screen.getByRole('combobox', { name: 'Grupa' }) as HTMLSelectElement).value).toBe(groupA.id)

  const deletes = apiCalls('DELETE')
  expect(deletes).toHaveLength(1)
  expect(deletes[0].url).toBe(`/api/courses/${active.id}/groups/${groupA.id}/members/${student}`)
  expect(new Headers(deletes[0].init?.headers).get(CSRF_HEADER)).toBe('cookie-token')
})

it('offers no changes in an archived course', async () => {
  serve()
  renderScreen()

  await chooseCourse(archived.id)
  await loadGroups()
  await chooseGroup(groupA.id)
  await screen.findByText(student)

  expect(screen.getByText(/Kurs je arhiviran/)).toBeTruthy()
  expect(screen.queryByRole('button', { name: 'Kreiraj grupu' })).toBeNull()
  expect(screen.queryByRole('button', { name: 'Dodaj člana' })).toBeNull()
  expect(screen.queryByRole('button', { name: /Ukloni člana/ })).toBeNull()
})

it('offers no member changes in an archived group', async () => {
  serve()
  renderScreen()

  await chooseCourse(active.id)
  await loadGroups()
  await chooseGroup(oldGroup.id)
  await screen.findByText('Grupa nema članova.')

  expect(screen.getByText(/Grupa je arhivirana/)).toBeTruthy()
  expect(screen.queryByRole('button', { name: 'Dodaj člana' })).toBeNull()
})

it('locks the group when the server answers that it was archived meanwhile', async () => {
  serve({
    [`POST /api/courses/${active.id}/groups/${groupA.id}/members`]: () => problem(409, 'Group is archived.'),
  })
  renderScreen()

  await chooseCourse(active.id)
  await loadGroups()
  await chooseGroup(groupA.id)
  await screen.findByText(student)
  fireEvent.change(screen.getByRole('textbox', { name: 'ID naloga studenta' }), { target: { value: newStudent } })
  fireEvent.click(screen.getByRole('button', { name: 'Dodaj člana' }))

  expect(await screen.findByText('Grupa je arhivirana, izmene nisu dozvoljene.')).toBeTruthy()
  expect(screen.queryByRole('button', { name: 'Dodaj člana' })).toBeNull()
  expect(screen.queryByRole('button', { name: /Ukloni člana/ })).toBeNull()
})

it('shows a safe message and no data when the course is not available to the user', async () => {
  serve({ [`GET /api/courses/${other.id}/groups`]: () => problem(404, 'Course not found.') })
  renderScreen()

  await chooseCourse(other.id)
  fireEvent.click(screen.getByRole('button', { name: 'Učitaj grupe' }))

  expect(await screen.findByText('Kurs ili grupa nisu dostupni.')).toBeTruthy()
  expect(screen.queryByRole('combobox', { name: 'Grupa' })).toBeNull()
})

it('clears protected data when the session ends with a 401', async () => {
  serve()
  renderScreen()
  await chooseCourse(active.id)
  await loadGroups()
  await chooseGroup(groupA.id)
  await screen.findByText(student)

  routes[`GET /api/courses/${active.id}/groups/${oldGroup.id}/members`] = () => json(401, {})
  await chooseGroup(oldGroup.id)

  expect(await screen.findByRole('link', { name: 'Prijavi se' })).toBeTruthy()
  expect(screen.queryByText(student)).toBeNull()
  expect(screen.queryByRole('combobox', { name: 'Kurs' })).toBeNull()
})

it('clears protected data on logout', async () => {
  serve()
  renderScreen()
  await chooseCourse(active.id)
  await loadGroups()

  fireEvent.click(screen.getByRole('button', { name: 'Odjava' }))

  expect(await screen.findByRole('link', { name: 'Prijavi se' })).toBeTruthy()
  expect(screen.queryByText(/Grupa A/)).toBeNull()
})

it('drops a late answer for the previous course after the course changed', async () => {
  const late = deferred()
  serve({
    [`GET /api/courses/${active.id}/groups`]: () => late.promise,
    [`GET /api/courses/${other.id}/groups`]: () => json(200, []),
  })
  renderScreen()

  await chooseCourse(active.id)
  fireEvent.click(screen.getByRole('button', { name: 'Učitaj grupe' }))
  await chooseCourse(other.id)
  await act(async () => late.resolve(json(200, [groupA])))

  const lateCall = apiCalls().find(call => call.url === `/api/courses/${active.id}/groups`)!
  expect(lateCall.init?.signal?.aborted).toBe(true)
  expect(screen.queryByRole('combobox', { name: 'Grupa' })).toBeNull()
  expect(screen.queryByText(/Grupa A/)).toBeNull()
  expect(screen.getByRole('button', { name: 'Učitaj grupe' })).toBeTruthy()
})

it('sends a member once even when the form is submitted twice', async () => {
  const pending = deferred()
  serve({ [`POST /api/courses/${active.id}/groups/${groupA.id}/members`]: () => pending.promise })
  renderScreen()
  await chooseCourse(active.id)
  await loadGroups()
  await chooseGroup(groupA.id)
  await screen.findByText(student)

  const input = screen.getByRole('textbox', { name: 'ID naloga studenta' })
  fireEvent.change(input, { target: { value: newStudent } })
  const form = input.closest('form')!
  fireEvent.submit(form)
  fireEvent.submit(form)
  await act(async () => pending.resolve(
    json(201, { id: 'm2', groupId: groupA.id, userId: newStudent, joinedAt: '2026-11-30T11:00:00Z' })))

  await screen.findByText(newStudent)
  expect(apiCalls('POST')).toHaveLength(1)
})

it('drops a member that someone else already removed', async () => {
  serve({
    [`DELETE /api/courses/${active.id}/groups/${groupA.id}/members/${student}`]: () =>
      problem(404, 'Group member not found.'),
  })
  renderScreen()
  await chooseCourse(active.id)
  await loadGroups()
  await chooseGroup(groupA.id)
  await screen.findByText(student)

  fireEvent.click(screen.getByRole('button', { name: `Ukloni člana ${student}` }))

  expect(await screen.findByText('Student više nije član ove grupe.')).toBeTruthy()
  expect(screen.queryByText(student)).toBeNull()
  expect(screen.getByRole('combobox', { name: 'Grupa' })).toBeTruthy()
})

it('shows material references honestly and drops the whole list on an ambiguous 404', async () => {
  const material = { type: 'Assignment', materialId: 'd0000000-0000-0000-0000-00000000000a' }
  const sibling = { type: 'Attachment', materialId: 'd0000000-0000-0000-0000-00000000000b' }
  serve({
    [`GET /api/courses/${active.id}/materials`]: () => json(200, [material, sibling]),
    [`GET /api/materials/Assignment/${material.materialId}`]: () => problem(404, 'Material not found.'),
  })
  renderScreen()
  await chooseCourse(active.id)

  expect(screen.getByText(/samo reference materijala/)).toBeTruthy()
  fireEvent.click(screen.getByRole('button', { name: 'Učitaj vidljive materijale' }))
  const list = await screen.findByRole('list', { name: 'Vidljivi materijali' })
  fireEvent.click(within(list).getByRole('button', { name: `Proveri pristup materijalu ${material.materialId}` }))

  // The same 404 also means "no longer in the course", so the sibling reference must go too
  expect(await screen.findByText('Materijal nije dostupan. Učitaj listu ponovo.')).toBeTruthy()
  expect(screen.queryByRole('list', { name: 'Vidljivi materijali' })).toBeNull()
  expect(screen.queryByText(sibling.materialId)).toBeNull()
})
// BL-M2-04: a malformed successful answer or a temporary outage never crashes the screen and is never
// shown as data or as success. Without validation each of these answers broke the render.
it.each([
  ['an object instead of the course list', { courses: [active] }],
  ['a list with null', [active, null]],
])('does not crash when the course list is %s', async (_, body) => {
  serve({ 'GET /api/courses': () => json(200, body) })
  renderScreen()

  expect(await screen.findByText('API je vratio neispravne podatke.')).toBeTruthy()
  expect(screen.queryByRole('combobox', { name: 'Kurs' })).toBeNull()
  expect(screen.queryByText(/neočekivane greške/)).toBeNull()
})

it('does not crash or claim success when the groups, members or materials are malformed', async () => {
  serve({
    [`GET /api/courses/${active.id}/groups/${groupA.id}/members`]: () => json(200, [null]),
    [`GET /api/courses/${active.id}/materials`]: () => json(200, [null, { type: 'Assignment' }]),
  })
  renderScreen()
  await chooseCourse(active.id)
  await loadGroups()
  await chooseGroup(groupA.id)

  expect(await screen.findByText('API je vratio neispravne podatke.')).toBeTruthy()
  expect(screen.queryByRole('list', { name: 'Članovi grupe' })).toBeNull()
  expect(screen.getByRole('button', { name: 'Ponovo učitaj članove' })).toBeTruthy()

  fireEvent.click(screen.getByRole('button', { name: 'Učitaj vidljive materijale' }))
  await vi.waitFor(() => expect(screen.getAllByText('API je vratio neispravne podatke.')).toHaveLength(2))
  expect(screen.queryByRole('list', { name: 'Vidljivi materijali' })).toBeNull()
  expect(screen.queryByText(/neočekivane greške/)).toBeNull()
})

it('shows a malformed group list as an error, not as loaded groups', async () => {
  serve({ [`GET /api/courses/${active.id}/groups`]: () => json(200, { groups: [groupA] }) })
  renderScreen()
  await chooseCourse(active.id)

  fireEvent.click(screen.getByRole('button', { name: 'Učitaj grupe' }))

  expect(await screen.findByText('API je vratio neispravne podatke.')).toBeTruthy()
  expect(screen.queryByText('Grupe su učitane.')).toBeNull()
  expect(screen.queryByRole('combobox', { name: 'Grupa' })).toBeNull()
})

it('shows a temporary outage safely and keeps the session', async () => {
  serve({ [`GET /api/courses/${active.id}/groups`]: () => problem(503, 'Group management is temporarily unavailable.') })
  renderScreen()
  await chooseCourse(active.id)

  fireEvent.click(screen.getByRole('button', { name: 'Učitaj grupe' }))

  expect(await screen.findByText('Upravljanje grupama je privremeno nedostupno. Pokušaj ponovo kasnije.')).toBeTruthy()
  expect(screen.queryByRole('link', { name: 'Prijavi se' })).toBeNull()
  expect(screen.getByRole('combobox', { name: 'Kurs' })).toBeTruthy()
})

it('reports an unconfirmed member change without success or a retry, and asks to read the members again', async () => {
  serve({
    [`POST /api/courses/${active.id}/groups/${groupA.id}/members`]: () =>
      problem(503, 'The group change could not be confirmed.'),
  })
  renderScreen()
  await chooseCourse(active.id)
  await loadGroups()
  await chooseGroup(groupA.id)
  await screen.findByText(student)

  fireEvent.change(screen.getByRole('textbox', { name: 'ID naloga studenta' }), { target: { value: newStudent } })
  fireEvent.click(screen.getByRole('button', { name: 'Dodaj člana' }))

  expect(await screen.findByText(
    'Izmena grupe nije potvrđena. Osveži prikaz i proveri trenutno stanje pre nego što pokušaš ponovo.')).toBeTruthy()
  expect(screen.queryByText('Član je dodat.')).toBeNull()
  expect(apiCalls('POST')).toHaveLength(1)
  // The shown members may be out of date: they are dropped and adding is closed until they are read again
  expect(screen.queryByText(student)).toBeNull()
  expect(screen.queryByRole('textbox', { name: 'ID naloga studenta' })).toBeNull()
  expect(screen.getByRole('button', { name: 'Ponovo učitaj članove' })).toBeTruthy()
})

it('treats a malformed answer to a created group as unconfirmed, not as created', async () => {
  serve({ [`POST /api/courses/${active.id}/groups`]: () => json(201, { id: 'g9' }) })
  renderScreen()
  await chooseCourse(active.id)
  await loadGroups()

  fireEvent.change(screen.getByRole('textbox', { name: 'Naziv nove grupe' }), { target: { value: 'Grupa C' } })
  fireEvent.click(screen.getByRole('button', { name: 'Kreiraj grupu' }))

  expect(await screen.findByText(
    'Server nije potvrdio izmenu. Osveži prikaz i proveri trenutno stanje pre nego što pokušaš ponovo.')).toBeTruthy()
  expect(screen.queryByText('Grupa je kreirana.')).toBeNull()
  expect(apiCalls('POST')).toHaveLength(1)
  // The group may exist now: the list is read again before another one can be created
  expect(screen.queryByRole('combobox', { name: 'Grupa' })).toBeNull()
  expect(screen.queryByRole('textbox', { name: 'Naziv nove grupe' })).toBeNull()
  expect(screen.getByRole('button', { name: 'Učitaj grupe' })).toBeTruthy()
})

// BL-M2-04 review: kept groups after a failed read are marked as earlier; after an unconfirmed change
// nothing can be changed again until the members have been read successfully
it('marks the kept groups as not verified after a failed read, until a read succeeds', async () => {
  serve()
  renderScreen()
  await chooseCourse(active.id)
  await loadGroups()

  routes[`GET /api/courses/${active.id}/groups`] = () => problem(503, 'Group management is temporarily unavailable.')
  fireEvent.click(screen.getByRole('button', { name: 'Učitaj grupe' }))

  expect(await screen.findByText('Prikazane grupe su od ranije i nisu potvrđene. Učitaj grupe ponovo.')).toBeTruthy()
  expect(screen.getByRole('combobox', { name: 'Grupa' })).toBeTruthy()

  routes[`GET /api/courses/${active.id}/groups`] = () => json(200, [groupA, oldGroup])
  fireEvent.click(screen.getByRole('button', { name: 'Učitaj grupe' }))

  expect(await screen.findByText('Grupe su učitane.')).toBeTruthy()
  expect(screen.queryByText(/od ranije i nisu potvrđene/)).toBeNull()
})

it('keeps member changes closed when the reconciliation read after an unconfirmed add fails', async () => {
  serve({
    [`POST /api/courses/${active.id}/groups/${groupA.id}/members`]: () => json(201, { id: 'm9' }),
  })
  renderScreen()
  await chooseCourse(active.id)
  await loadGroups()
  await chooseGroup(groupA.id)
  await screen.findByText(student)

  fireEvent.change(screen.getByRole('textbox', { name: 'ID naloga studenta' }), { target: { value: newStudent } })
  fireEvent.click(screen.getByRole('button', { name: 'Dodaj člana' }))
  await screen.findByRole('button', { name: 'Ponovo učitaj članove' })

  routes[`GET /api/courses/${active.id}/groups/${groupA.id}/members`] = () => problem(503, 'Service down')
  fireEvent.click(screen.getByRole('button', { name: 'Ponovo učitaj članove' }))

  expect(await screen.findByText('Servis je privremeno nedostupan. Pokušaj ponovo kasnije.')).toBeTruthy()
  expect(screen.queryByText('Član je dodat.')).toBeNull()
  expect(screen.queryByRole('textbox', { name: 'ID naloga studenta' })).toBeNull()
  expect(screen.queryByRole('button', { name: `Ukloni člana ${student}` })).toBeNull()
  expect(apiCalls('POST')).toHaveLength(1)
})
