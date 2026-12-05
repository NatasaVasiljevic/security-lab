
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { MemoryRouter } from 'react-router-dom'
import { AuthProvider, useAuth } from '../auth/AuthContext'
import { CSRF_COOKIE, CSRF_HEADER, CSRF_TOKEN_URL } from '../auth/csrf'
import CoursesPage from './CoursesPage'

// ACC-01 page with the real AuthProvider, apiFetch and csrfFetch.
// The global fetch plays the server.

type Call = { url: string; method: string; init?: RequestInit }
type Handler = (call: Call) => Response | Promise<Response>

const teacher = {
  userId: '00000000-0000-0000-0000-000000000001',
  level: 'Active',
}

const oib = course(
  '21000000-0000-0000-0000-000000000001',
  'OIB-2026',
  'Osnove bezbednosti',
  'Active',
)

const web = course(
  '21000000-0000-0000-0000-000000000002',
  'WEB-2026',
  'Veb bezbednost',
  'Active',
)

const old = course(
  '21000000-0000-0000-0000-000000000003',
  'OIB-2025',
  'Prethodna generacija',
  'Archived',
)

const created = course(
  '21000000-0000-0000-0000-000000000004',
  'NEW-2027',
  'Novi kurs',
  'Active',
)

function course(
  id: string,
  code: string,
  name: string,
  status: 'Active' | 'Archived',
) {
  return {
    id,
    code,
    name,
    description: `Opis ${code}`,
    status,
    createdAt: '2026-11-01T00:00:00Z',
    archivedAt:
      status === 'Archived'
        ? '2026-11-20T00:00:00Z'
        : null,
  }
}

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), {
    status,
    headers: {
      'Content-Type': 'application/json',
    },
  })

const problem = (status: number, detail: string) =>
  json(status, { status, detail })

let calls: Call[]
let routes: Record<string, Handler>
let serverCourses: ReturnType<typeof course>[]

function serve(
  extra: Record<string, Handler> = {},
  me: Handler = () => json(200, teacher),
) {
  serverCourses = [oib, web, old]

  routes = {
    'GET /api/auth/me': me,
    [`GET ${CSRF_TOKEN_URL}`]: () =>
      json(200, { token: 'fresh-token' }),

    'POST /api/auth/logout': () =>
      new Response(null, { status: 204 }),

    'GET /api/courses': () =>
      json(200, serverCourses),

    ...extra,
  }

  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const call = {
        url: String(input),
        method: (init?.method ?? 'GET').toUpperCase(),
        init,
      }

      calls.push(call)

      const handler = routes[`${call.method} ${call.url}`]

      if (!handler) {
        throw new Error(
          `Unexpected request: ${call.method} ${call.url}`,
        )
      }

      return handler(call)
    }),
  )
}

function LogoutButton() {
  const { logout, user } = useAuth()

  return user ? (
    <button type="button" onClick={() => void logout()}>
      Odjava
    </button>
  ) : null
}

function renderPage() {
  render(
    <MemoryRouter>
      <AuthProvider>
        <CoursesPage />
        <LogoutButton />
      </AuthProvider>
    </MemoryRouter>,
  )
}

function deferred() {
  let resolve!: (response: Response) => void

  const promise = new Promise<Response>(done => {
    resolve = done
  })

  return { promise, resolve }
}

const courseCalls = (method?: string) =>
  calls.filter(
    call =>
      call.url.startsWith('/api/courses') &&
      (!method || call.method === method),
  )

const card = (name: string) =>
  screen.getByRole('heading', { name }).closest('article')!

async function fillAndSave(code: string, name: string) {
  fireEvent.click(
    screen.getByRole('button', { name: '+ Novi kurs' }),
  )

  fireEvent.change(
    screen.getByLabelText('Šifra kursa *'),
    { target: { value: code } },
  )

  fireEvent.change(
    screen.getByLabelText('Naziv kursa *'),
    { target: { value: name } },
  )

  fireEvent.click(
    screen.getByRole('button', { name: 'Sačuvaj kurs' }),
  )
}

beforeEach(() => {
  calls = []

  Object.defineProperty(document, 'cookie', {
    configurable: true,
    get: () => `${CSRF_COOKIE}=cookie-token`,
  })
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  Reflect.deleteProperty(document, 'cookie')
})

it('asks a signed-out visitor to sign in and loads no courses', async () => {
  serve({}, () => json(401, {}))
  renderPage()

  expect(
    await screen.findByRole('link', { name: 'Prijavi se' }),
  ).toBeTruthy()

  expect(courseCalls()).toHaveLength(0)
})

it('shows persisted courses from the server, with search and filter, and no demo notes', async () => {
  serve()
  renderPage()

  await screen.findByRole('heading', {
    name: 'Osnove bezbednosti',
  })

  expect(screen.getByText('Prikazano: 3 / 3')).toBeTruthy()

  expect(
    screen.queryByText(/tokom ove sesije|nema GET endpoint/i),
  ).toBeNull()

  expect(
    within(card('Prethodna generacija')).queryByRole(
      'button',
      { name: /Arhiviraj/ },
    ),
  ).toBeNull()

  fireEvent.change(screen.getByLabelText('Pretraga'), {
    target: { value: 'veb' },
  })

  expect(screen.getByText('Prikazano: 1 / 3')).toBeTruthy()

  fireEvent.change(screen.getByLabelText('Pretraga'), {
    target: { value: '' },
  })

  fireEvent.change(screen.getByLabelText('Status'), {
    target: { value: 'Archived' },
  })

  expect(screen.getByText('Prikazano: 1 / 3')).toBeTruthy()

  const get = courseCalls('GET')[0]

  expect(
    new Headers(get.init?.headers).has('X-Test-User'),
  ).toBe(false)

  expect(get.init?.credentials).toBe('same-origin')
})

it('creates a course with CSRF and shows the list the server returns afterwards', async () => {
  serve({
    'POST /api/courses': () => {
      serverCourses = [...serverCourses, created]
      return json(201, created)
    },
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Osnove bezbednosti',
  })

  await fillAndSave('new-2027', 'Novi kurs')

  expect(
    await screen.findByText('Kurs "Novi kurs" je kreiran.'),
  ).toBeTruthy()

  expect(
    screen.getByRole('heading', { name: 'Novi kurs' }),
  ).toBeTruthy()

  expect(
    screen.queryByLabelText('Šifra kursa *'),
  ).toBeNull()

  const post = courseCalls('POST')[0]

  expect(JSON.parse(String(post.init?.body))).toMatchObject({
    code: 'NEW-2027',
    name: 'Novi kurs',
  })

  expect(
    new Headers(post.init?.headers).get(CSRF_HEADER),
  ).toBe('cookie-token')

  expect(
    new Headers(post.init?.headers).has('X-Test-User'),
  ).toBe(false)

  expect(courseCalls('GET')).toHaveLength(2)
})

it('reports a created course as created when only the list refresh fails, so it is not sent again', async () => {
  let listReads = 0

  serve({
    'GET /api/courses': () =>
      ++listReads === 2
        ? problem(500, 'boom')
        : json(200, serverCourses),

    'POST /api/courses': () => {
      serverCourses = [...serverCourses, created]
      return json(201, created)
    },
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Osnove bezbednosti',
  })

  await fillAndSave('NEW-2027', 'Novi kurs')

  const alert = await screen.findByRole('alert')

  expect(alert.textContent).toContain(
    'Kurs "Novi kurs" je kreiran.',
  )

  expect(alert.textContent).toContain(
    'Lista nije osvežena',
  )

  expect(
    screen.queryByRole('button', { name: 'Sačuvaj kurs' }),
  ).toBeNull()

  expect(courseCalls('POST')).toHaveLength(1)

  fireEvent.click(
    screen.getByRole('button', { name: 'Osveži listu' }),
  )

  expect(
    await screen.findByRole('heading', { name: 'Novi kurs' }),
  ).toBeTruthy()

  expect(courseCalls('POST')).toHaveLength(1)
})

it('reports an archive as done but drops the list when the refresh is forbidden', async () => {
  let listReads = 0

  serve({
    'GET /api/courses': () =>
      ++listReads === 2
        ? problem(403, 'forbidden')
        : json(200, serverCourses),

    [`POST /api/courses/${web.id}/archive`]: () =>
      new Response(null, { status: 204 }),
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Veb bezbednost',
  })

  fireEvent.click(
    within(card('Veb bezbednost')).getByRole('button', {
      name: 'Arhiviraj kurs WEB-2026',
    }),
  )

  fireEvent.click(
    within(screen.getByRole('dialog')).getByRole('button', {
      name: 'Potvrdi arhiviranje',
    }),
  )

  // The archive is confirmed, but protected course data
  // must no longer be shown after access is lost.

  const alert = await screen.findByRole('alert')

  expect(alert.textContent).toContain('Kurs je arhiviran.')

  expect(alert.textContent).toContain(
    'Nemaš dozvolu za ovu radnju.',
  )

  expect(alert.textContent).not.toContain('Veb bezbednost')

  expect(
    screen.queryByText(/Veb bezbednost|WEB-2026/),
  ).toBeNull()

  expect(courseCalls('POST')).toHaveLength(1)

  expect(
    screen.queryByRole('heading', {
      name: 'Osnove bezbednosti',
    }),
  ).toBeNull()

  expect(screen.queryByRole('dialog')).toBeNull()
})

it('creates once even when the form is submitted twice', async () => {
  const pending = deferred()

  serve({
    'POST /api/courses': () => pending.promise,
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Osnove bezbednosti',
  })

  fireEvent.click(
    screen.getByRole('button', { name: '+ Novi kurs' }),
  )

  fireEvent.change(
    screen.getByLabelText('Šifra kursa *'),
    { target: { value: 'NEW-2027' } },
  )

  fireEvent.change(
    screen.getByLabelText('Naziv kursa *'),
    { target: { value: 'Novi kurs' } },
  )

  const form = screen
    .getByLabelText('Šifra kursa *')
    .closest('form')!

  fireEvent.submit(form)
  fireEvent.submit(form)

  serverCourses = [...serverCourses, created]

  await act(async () => pending.resolve(json(201, created)))

  await screen.findByText('Kurs "Novi kurs" je kreiran.')

  expect(courseCalls('POST')).toHaveLength(1)
})

it('keeps the form and the list when the server refuses a duplicate code', async () => {
  serve({
    'POST /api/courses': () =>
      problem(409, 'Course code already exists.'),
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Osnove bezbednosti',
  })

  await fillAndSave('OIB-2026', 'Dupli')

  expect(
    await screen.findByRole('alert'),
  ).toHaveProperty(
    'textContent',
    'Kurs sa tom šifrom već postoji.',
  )

  expect(
    screen.getByLabelText('Šifra kursa *'),
  ).toBeTruthy()

  expect(screen.getByText('Prikazano: 3 / 3')).toBeTruthy()
})

it('rereads the list when creating is not allowed, so only allowed data stays', async () => {
  serve({
    'POST /api/courses': () =>
      problem(403, 'Not allowed to create courses.'),
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Osnove bezbednosti',
  })

  serverCourses = [oib]

  await fillAndSave('NEW-2027', 'Novi kurs')

  expect(
    await screen.findByText('Nemaš pravo da kreiraš kurs.'),
  ).toBeTruthy()

  await screen.findByText('Prikazano: 1 / 1')

  expect(
    screen.queryByRole('heading', { name: 'Veb bezbednost' }),
  ).toBeNull()
})

it('archives with CSRF and shows the server state afterwards', async () => {
  serve({
    [`POST /api/courses/${web.id}/archive`]: () => {
      serverCourses = serverCourses.map(c =>
        c.id === web.id
          ? { ...c, status: 'Archived' as const }
          : c,
      )

      return new Response(null, { status: 204 })
    },
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Veb bezbednost',
  })

  fireEvent.click(
    within(card('Veb bezbednost')).getByRole('button', {
      name: 'Arhiviraj kurs WEB-2026',
    }),
  )

  fireEvent.click(
    within(screen.getByRole('dialog')).getByRole('button', {
      name: 'Potvrdi arhiviranje',
    }),
  )

  expect(
    await screen.findByText(
      'Kurs "Veb bezbednost" je arhiviran.',
    ),
  ).toBeTruthy()

  expect(
    within(card('Veb bezbednost')).getByText('Arhiviran'),
  ).toBeTruthy()

  expect(
    within(card('Veb bezbednost')).queryByRole('button', {
      name: /Arhiviraj/,
    }),
  ).toBeNull()

  const post = courseCalls('POST')[0]

  expect(
    new Headers(post.init?.headers).get(CSRF_HEADER),
  ).toBe('cookie-token')
})

it.each([
  [
    404,
    'Course not found.',
    'Kurs nije dostupan.',
  ],
  [
    409,
    'Course was modified concurrently. Please retry.',
    'Kurs je u međuvremenu izmenjen. Lista je osvežena, pokušaj ponovo.',
  ],
])('rereads the list after archive answers %i', async (status, detail, message) => {
  serve({
    [`POST /api/courses/${web.id}/archive`]: () =>
      problem(status, detail),
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Veb bezbednost',
  })

  serverCourses = [oib, old]

  fireEvent.click(
    within(card('Veb bezbednost')).getByRole('button', {
      name: 'Arhiviraj kurs WEB-2026',
    }),
  )

  fireEvent.click(
    within(screen.getByRole('dialog')).getByRole('button', {
      name: 'Potvrdi arhiviranje',
    }),
  )

  expect(await screen.findByText(message)).toBeTruthy()

  await screen.findByText('Prikazano: 2 / 2')

  expect(
    screen.queryByRole('heading', { name: 'Veb bezbednost' }),
  ).toBeNull()

  expect(screen.queryByRole('dialog')).toBeNull()
})

// T1 regressions: details and pending actions follow
// the server's list, never an older one.

async function openDetails(target: { code: string }) {
  fireEvent.click(
    screen.getByRole('button', {
      name: `Detalji kursa ${target.code}`,
    }),
  )

  return screen.findByRole('region', {
    name: 'Detalji kursa',
  })
}

it('closes the details of a course that a successful refresh no longer returns', async () => {
  serve({
    [`GET /api/courses/${web.id}`]: () => json(200, web),
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Veb bezbednost',
  })

  await openDetails(web)

  serverCourses = [oib, old]

  fireEvent.click(
    screen.getByRole('button', { name: 'Osveži listu' }),
  )

  await screen.findByText('Prikazano: 2 / 2')

  expect(
    screen.queryByRole('region', { name: 'Detalji kursa' }),
  ).toBeNull()

  expect(screen.queryByText(`Opis ${web.code}`)).toBeNull()
})

it('shows the server version of open details after a successful refresh', async () => {
  serve({
    [`GET /api/courses/${oib.id}`]: () => json(200, oib),
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Osnove bezbednosti',
  })

  const before = await openDetails(oib)

  expect(within(before).getByText('Aktivan')).toBeTruthy()

  serverCourses = [
    {
      ...oib,
      status: 'Archived' as const,
      archivedAt: '2026-11-30T00:00:00Z',
    },
    web,
    old,
  ]

  fireEvent.click(
    screen.getByRole('button', { name: 'Osveži listu' }),
  )

  const after = await screen.findByRole('region', {
    name: 'Detalji kursa',
  })

  // Status and the archive date row both read "Arhiviran"
  // once the server version is shown.

  await vi.waitFor(() =>
    expect(within(after).queryByText('Aktivan')).toBeNull(),
  )

  expect(
    within(after).getAllByText('Arhiviran').length,
  ).toBeGreaterThan(0)
})

it('drops the list and the open details when the refresh after a create is forbidden, without repeating the create', async () => {
  let listReads = 0

  serve({
    'GET /api/courses': () =>
      ++listReads === 2
        ? problem(403, 'forbidden')
        : json(200, serverCourses),

    [`GET /api/courses/${oib.id}`]: () => json(200, oib),

    'POST /api/courses': () => json(201, created),
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Osnove bezbednosti',
  })

  await openDetails(oib)

  await fillAndSave('NEW-2027', 'Novi kurs')

  const alert = await screen.findByRole('alert')

  expect(alert.textContent).toContain('Kurs je kreiran.')
  expect(alert.textContent).not.toContain('Novi kurs')

  // Course data only; the page's own "+ Novi kurs"
  // button is not course data.

  expect(
    screen.queryByText(
      /Osnove bezbednosti|OIB-2026|NEW-2027/,
    ),
  ).toBeNull()

  expect(
    screen.queryByRole('heading', { name: 'Novi kurs' }),
  ).toBeNull()

  expect(
    screen.queryByRole('region', { name: 'Detalji kursa' }),
  ).toBeNull()

  expect(
    screen.queryByRole('heading', {
      name: 'Osnove bezbednosti',
    }),
  ).toBeNull()

  expect(courseCalls('POST')).toHaveLength(1)
})

it('drops the old list when the reread after a 404 archive fails, so the refused course is not shown', async () => {
  let listReads = 0

  serve({
    'GET /api/courses': () =>
      ++listReads === 2
        ? problem(500, 'boom')
        : json(200, serverCourses),

    [`POST /api/courses/${web.id}/archive`]: () =>
      problem(404, 'Course not found.'),
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Veb bezbednost',
  })

  fireEvent.click(
    within(card('Veb bezbednost')).getByRole('button', {
      name: 'Arhiviraj kurs WEB-2026',
    }),
  )

  fireEvent.click(
    within(screen.getByRole('dialog')).getByRole('button', {
      name: 'Potvrdi arhiviranje',
    }),
  )

  const alert = await screen.findByRole('alert')

  await vi.waitFor(() =>
    expect(alert.textContent).toContain('Lista nije osvežena'),
  )

  expect(alert.textContent).toContain('Kurs nije dostupan.')

  expect(
    screen.queryByRole('heading', { name: 'Veb bezbednost' }),
  ).toBeNull()

  expect(screen.queryByRole('dialog')).toBeNull()

  expect(courseCalls('POST')).toHaveLength(1)

  fireEvent.click(
    screen.getByRole('button', { name: 'Osveži listu' }),
  )

  expect(
    await screen.findByRole('heading', {
      name: 'Osnove bezbednosti',
    }),
  ).toBeTruthy()
})

it('shows course details from the server', async () => {
  serve({
    [`GET /api/courses/${old.id}`]: () => json(200, old),
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Prethodna generacija',
  })

  fireEvent.click(
    screen.getByRole('button', {
      name: 'Detalji kursa OIB-2025',
    }),
  )

  const details = await screen.findByRole('region', {
    name: 'Detalji kursa',
  })

  expect(within(details).getByText('OIB-2025')).toBeTruthy()

  expect(
    within(details).getAllByText('Arhiviran').length,
  ).toBeGreaterThan(0)
})

it('never shows a raw server error', async () => {
  serve({
    'GET /api/courses': () =>
      problem(
        500,
        'Npgsql.PostgresException at Host=db;Password=secret',
      ),
  })

  renderPage()

  expect(
    await screen.findByText('Zahtev nije uspeo. Pokušaj ponovo.'),
  ).toBeTruthy()

  expect(screen.queryByText(/Password|Npgsql/)).toBeNull()
})

it('clears the courses when the session ends with a 401', async () => {
  serve({
    [`GET /api/courses/${oib.id}`]: () => json(401, {}),
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Osnove bezbednosti',
  })

  fireEvent.click(
    screen.getByRole('button', {
      name: 'Detalji kursa OIB-2026',
    }),
  )

  expect(
    await screen.findByRole('link', { name: 'Prijavi se' }),
  ).toBeTruthy()

  expect(
    screen.queryByRole('heading', {
      name: 'Osnove bezbednosti',
    }),
  ).toBeNull()
})

it('clears the courses on logout and drops a list that arrives late', async () => {
  const late = deferred()

  serve({
    'GET /api/courses': () => late.promise,
  })

  renderPage()

  await vi.waitFor(() =>
    expect(courseCalls('GET').length).toBeGreaterThan(0),
  )

  fireEvent.click(
    await screen.findByRole('button', { name: 'Odjava' }),
  )

  await screen.findByRole('link', { name: 'Prijavi se' })

  // The signed-out UI can appear before passive unmount cleanup aborts the request.
  // Keep the response pending until that cleanup has actually run.
  await vi.waitFor(() => {
    expect(
      courseCalls('GET').every(
        call => call.init?.signal?.aborted,
      ),
    ).toBe(true)
  })

  await act(async () =>
    late.resolve(json(200, [oib, web, old])),
  )

  expect(
    screen.queryByRole('heading', {
      name: 'Osnove bezbednosti',
    }),
  ).toBeNull()
})

// ACC-01 additional functional regression tests

it('shows an empty state when the server returns no courses', async () => {
  serve({
    'GET /api/courses': () => json(200, []),
  })

  renderPage()

  expect(
    await screen.findByText(
      'Nema kurseva za prikaz',
      { exact: false },
    ),
  ).toBeTruthy()

  expect(screen.getByText('Prikazano: 0 / 0')).toBeTruthy()

  expect(screen.queryByRole('article')).toBeNull()

  expect(courseCalls('POST')).toHaveLength(0)
})

it.each([
  ['missing course code', '', 'Novi kurs'],
  ['missing course name', 'NEW-2027', ''],
  [
    'course code longer than 32 characters',
    'A'.repeat(33),
    'Novi kurs',
  ],
  [
    'course name longer than 200 characters',
    'NEW-2027',
    'A'.repeat(201),
  ],
])('rejects invalid input: %s without sending a request', async (_, code, name) => {
  serve()
  renderPage()

  await screen.findByRole('heading', {
    name: 'Osnove bezbednosti',
  })

  fireEvent.click(
    screen.getByRole('button', { name: '+ Novi kurs' }),
  )

  const codeInput = screen.getByLabelText(/ifra kursa/i)
  const nameInput = screen.getByLabelText('Naziv kursa *')

  fireEvent.change(codeInput, {
    target: { value: code },
  })

  fireEvent.change(nameInput, {
    target: { value: name },
  })

  fireEvent.submit(codeInput.closest('form')!)

  const alert = await screen.findByRole('alert')

  expect(alert.textContent?.trim()).toBeTruthy()

  expect(courseCalls('POST')).toHaveLength(0)

  expect(
    screen.getByLabelText(/ifra kursa/i),
  ).toBeTruthy()
})

it('cancels course archival without sending a mutation request', async () => {
  serve()
  renderPage()

  await screen.findByRole('heading', {
    name: 'Veb bezbednost',
  })

  fireEvent.click(
    within(card('Veb bezbednost')).getByRole('button', {
      name: 'Arhiviraj kurs WEB-2026',
    }),
  )

  const dialog = screen.getByRole('dialog')

  fireEvent.click(
    within(dialog).getByRole('button', {
      name: 'Otkaži',
    }),
  )

  expect(screen.queryByRole('dialog')).toBeNull()

  expect(courseCalls('POST')).toHaveLength(0)

  expect(
    within(card('Veb bezbednost')).getByText('Aktivan'),
  ).toBeTruthy()

  expect(
    within(card('Veb bezbednost')).getByRole('button', {
      name: 'Arhiviraj kurs WEB-2026',
    }),
  ).toBeTruthy()
})

// ACC-01 archive dialog focus integration tests

it('restores focus to the archive button when the dialog is cancelled with Escape', async () => {
  serve()
  renderPage()

  await screen.findByRole('heading', {
    name: 'Veb bezbednost',
  })

  const archiveButton = within(
    card('Veb bezbednost'),
  ).getByRole('button', {
    name: 'Arhiviraj kurs WEB-2026',
  })

  archiveButton.focus()

  expect(document.activeElement).toBe(archiveButton)

  fireEvent.click(archiveButton)

  const dialog = screen.getByRole('dialog')

  const cancelButton = within(dialog).getByRole('button', {
    name: 'Otkaži',
  })

  expect(document.activeElement).toBe(cancelButton)

  fireEvent.keyDown(cancelButton, {
    key: 'Escape',
  })

  expect(screen.queryByRole('dialog')).toBeNull()

  expect(document.activeElement).toBe(archiveButton)

  expect(courseCalls('POST')).toHaveLength(0)
})

it('focuses the courses heading after successful archival removes the original archive button', async () => {
  serve({
    [`POST /api/courses/${web.id}/archive`]: () => {
      serverCourses = serverCourses.map(c =>
        c.id === web.id
          ? {
              ...c,
              status: 'Archived' as const,
              archivedAt: '2026-12-01T00:00:00Z',
            }
          : c,
      )

      return new Response(null, { status: 204 })
    },
  })

  renderPage()

  await screen.findByRole('heading', {
    name: 'Veb bezbednost',
  })

  const archiveButton = within(
    card('Veb bezbednost'),
  ).getByRole('button', {
    name: 'Arhiviraj kurs WEB-2026',
  })

  archiveButton.focus()

  fireEvent.click(archiveButton)

  const dialog = screen.getByRole('dialog')

  fireEvent.click(
    within(dialog).getByRole('button', {
      name: 'Potvrdi arhiviranje',
    }),
  )

  await screen.findByText(
    'Kurs "Veb bezbednost" je arhiviran.',
  )

  expect(screen.queryByRole('dialog')).toBeNull()

  expect(
    within(card('Veb bezbednost')).queryByRole('button', {
      name: /Arhiviraj/,
    }),
  ).toBeNull()

  expect(archiveButton.isConnected).toBe(false)

  await vi.waitFor(() =>
    expect(document.activeElement).toBe(
      screen.getByRole('heading', {
        name: 'Kursevi',
        level: 2,
      }),
    ),
  )

  expect(courseCalls('POST')).toHaveLength(1)
})

// BL-M2-04: a malformed successful answer or a temporary outage never crashes the page and is never
// shown as data or as success. Without validation an object as the list broke `list.filter`.
it('does not crash when the course list answer is an object', async () => {
  serve({ 'GET /api/courses': () => json(200, { courses: [oib] }) })
  renderPage()

  expect(await screen.findByText('API je vratio neispravne podatke.')).toBeTruthy()
  expect(screen.queryByText(/Prikazano:/)).toBeNull()
  expect(screen.queryByText(oib.name)).toBeNull()
  expect(screen.queryByText(/neočekivane greške/)).toBeNull()
})

it('does not show course details from a malformed answer', async () => {
  serve({ [`GET /api/courses/${oib.id}`]: () => json(200, { ...oib, status: 'Deleted' }) })
  renderPage()
  await screen.findByRole('heading', { name: oib.name })

  fireEvent.click(within(card(oib.name)).getByRole('button', { name: /Detalji/ }))

  expect(await screen.findByText('API je vratio neispravne podatke.')).toBeTruthy()
  expect(screen.queryByRole('heading', { name: 'Detalji kursa' })).toBeNull()
})

it('shows a temporary outage of the course list safely and keeps the session', async () => {
  serve({ 'GET /api/courses': () => problem(503, 'Npgsql timeout at Host=db;Password=secret') })
  renderPage()

  expect(await screen.findByText('Servis je privremeno nedostupan. Pokušaj ponovo kasnije.')).toBeTruthy()
  expect(screen.queryByText(/Password|Npgsql/)).toBeNull()
  expect(screen.queryByRole('link', { name: 'Prijavi se' })).toBeNull()
})

it.each([
  ['an unconfirmed commit', () => problem(503, 'Course change commit could not be confirmed.'),
    'Izmena kursa nije potvrđena. Osveži listu i proveri stanje kursa pre nego što pokušaš ponovo.'],
  ['a malformed 201 answer', () => json(201, { id: created.id }),
    'Server nije potvrdio izmenu. Osveži prikaz i proveri trenutno stanje pre nego što pokušaš ponovo.'],
])('reports %s of a create without success or a retry, and shows the server list', async (_, answer, message) => {
  serve({
    'POST /api/courses': () => {
      // The change did happen on the server; only its answer is missing
      serverCourses = [...serverCourses, created]
      return answer()
    },
  })
  renderPage()
  await screen.findByRole('heading', { name: oib.name })

  await fillAndSave(created.code, created.name)

  expect(await screen.findByText(message)).toBeTruthy()
  expect(screen.queryByText(`Kurs "${created.name}" je kreiran.`)).toBeNull()
  expect(courseCalls('POST')).toHaveLength(1)
  // The list was read again, so the course shows up if it was created
  expect(await screen.findByRole('heading', { name: created.name })).toBeTruthy()
  expect(courseCalls('GET').length).toBeGreaterThanOrEqual(2)
})

// BL-M2-04 review: a list kept after a failed read is marked as earlier, never shown as verified
it.each([
  ['a temporary outage', () => problem(503, 'Service down')],
  ['a malformed answer', () => json(200, { courses: [] })],
])('marks the kept list as not verified after %s, until a read succeeds', async (_, failed) => {
  serve()
  renderPage()
  await screen.findByRole('heading', { name: oib.name })
  expect(screen.queryByText(/od ranije i nije potvrđena/)).toBeNull()

  routes['GET /api/courses'] = failed
  fireEvent.click(screen.getByRole('button', { name: 'Osveži listu' }))

  expect(await screen.findByText(/od ranije i nije potvrđena/)).toBeTruthy()
  // 503 or a bad answer is not lost access: the list stays, the session stays
  expect(screen.getByRole('heading', { name: oib.name })).toBeTruthy()
  expect(screen.queryByRole('link', { name: 'Prijavi se' })).toBeNull()

  routes['GET /api/courses'] = () => json(200, serverCourses)
  fireEvent.click(screen.getByRole('button', { name: 'Osveži listu' }))

  await vi.waitFor(() => expect(screen.queryByText(/od ranije i nije potvrđena/)).toBeNull())
})

it('closes the form after an unconfirmed create and blocks another create while the list cannot be read', async () => {
  serve({
    'POST /api/courses': () => {
      routes['GET /api/courses'] = () => problem(503, 'Service down')
      return problem(503, 'Course change commit could not be confirmed.')
    },
  })
  renderPage()
  await screen.findByRole('heading', { name: oib.name })

  await fillAndSave(created.code, created.name)

  expect(await screen.findByText(/Izmena kursa nije potvrđena\. .*Lista nije osvežena/)).toBeTruthy()
  expect(screen.queryByText(/je kreiran/)).toBeNull()
  expect(screen.queryByRole('button', { name: 'Sačuvaj kurs' })).toBeNull()
  expect((screen.getByRole('button', { name: '+ Novi kurs' }) as HTMLButtonElement).disabled).toBe(true)
  // Nothing of the earlier list stays, and the create was sent once
  expect(screen.queryByRole('heading', { name: oib.name })).toBeNull()
  expect(courseCalls('POST')).toHaveLength(1)
})
