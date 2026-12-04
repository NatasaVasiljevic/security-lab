import {
    afterEach,
    beforeEach,
    describe,
    expect,
    it,
    vi,
} from 'vitest'
import type { ReactNode } from 'react'
import {
    act,
    cleanup,
    fireEvent,
    render,
    screen,
} from '@testing-library/react'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { session, setFetcher } from '../api/http'
import LabPreviewPage from './LabPreviewPage'
import StudentLabPage from './StudentLabPage'
import LabVisibilitySection from './LabVisibilitySection'
import {
    DRAFT_LAB_ID,
    handleLabMock,
    resetLabMock,
    setMockLabState,
} from './mock'

const auth = vi.hoisted(() => ({
    user: { userId: 'teacher-session', level: 'Active' } as
        { userId: string; level: string } | null,
    isLoading: false,
}))

vi.mock('../auth/AuthContext', () => ({
    useAuth: () => ({
        user: auth.user,
        isLoading: auth.isLoading,
    }),
}))

const FIRST_ANSWER = 'SYNTHETIC_FLOW_ANSWER_A_6328'
const SECOND_ANSWER = 'SYNTHETIC_FLOW_ANSWER_B_6328'

const requests: { path: string; method: string }[] = []

function TestRouter({ children }: { children: ReactNode }) {
    return (
        <MemoryRouter initialEntries={['/labs']}>
            <Routes>
                <Route path="/labs" element={children} />
                <Route
                    path="/login"
                    element={<h1>Prijava</h1>}
                />
            </Routes>
        </MemoryRouter>
    )
}

function mockResponse(
    path: string,
    init: RequestInit = {},
): Response {
    const response = handleLabMock(path, init)

    if (response !== undefined) {
        return response
    }

    return new Response(
        JSON.stringify({ code: 'unsupported_mock_route' }),
        {
            status: 404,
            headers: { 'Content-Type': 'application/json' },
        },
    )
}

async function openAndFillKeyForm() {
    fireEvent.click(
        await screen.findByRole('button', {
            name: 'Unesi evaluator ključ',
        }),
    )

    const inputs = screen.getAllByRole('textbox') as HTMLTextAreaElement[]

    expect(inputs).toHaveLength(2)
    expect(inputs.every(input => input.value === '')).toBe(true)

    fireEvent.change(inputs[0], {
        target: { value: FIRST_ANSWER },
    })
    fireEvent.change(inputs[1], {
        target: { value: SECOND_ANSWER },
    })

    return inputs
}

beforeEach(() => {
    vi.stubEnv('DEV', true)
    vi.stubEnv('MODE', 'mock')
    auth.user = { userId: 'teacher-session', level: 'Active' }
    auth.isLoading = false
    session.set(null)
    resetLabMock()
    requests.length = 0

    setFetcher(async (path, init = {}) => {
        requests.push({
            path,
            method: init.method || 'GET',
        })

        return mockResponse(path, init)
    })
})

afterEach(() => {
    cleanup()
    resetLabMock()
    vi.unstubAllEnvs()
    session.set(null)
    setFetcher((input, init) => fetch(input, init))
})

describe('Povezani ekrani i mock API', () => {
    it('unos ključa → pregled → simulirana objava → studentski prikaz → arhiva', async () => {
        const { container, rerender } = render(
            <TestRouter>
                <LabPreviewPage
                    labId={DRAFT_LAB_ID}
                    user="teacher"
                />
            </TestRouter>,
        )

        await screen.findByText('Nacrt')

        const inputs = await openAndFillKeyForm()

        fireEvent.click(
            screen.getByRole('button', {
                name: 'Sačuvaj ključ',
            }),
        )

        await screen.findByText(
            'Ključ je sačuvan. Polja su obrisana.',
        )

        expect(inputs.every(input => input.value === '')).toBe(true)

        const keyRequests = requests.filter(request =>
            request.path.endsWith('/evaluator-key'),
        )

        expect(keyRequests.map(request => request.method)).toEqual([
            'PUT',
        ])

        fireEvent.click(
            screen.getByRole('button', {
                name: 'Zatvori unos ključa',
            }),
        )

        expect(screen.queryByRole('textbox')).toBeNull()

        const publicTexts = [
            'Osnove kontrole pristupa',
            'Razlikovanje autentikacije i autorizacije.',
            'Objasni razliku između autentikacije i autorizacije.',
            'Navedi primer provere pristupa laboratoriji.',
        ]

        for (const text of publicTexts) {
            expect(screen.getByText(text)).toBeTruthy()
        }

        // Simulacija događaja objave, ne stvarni backend poziv.
        expect(setMockLabState(DRAFT_LAB_ID, 'Published')).toBe(true)

        rerender(
            <TestRouter>
                <StudentLabPage
                    key="published"
                    labId={DRAFT_LAB_ID}
                    user="student"
                />
            </TestRouter>,
        )

        await screen.findByRole('heading', {
            name: 'Osnove kontrole pristupa',
        })

        for (const text of publicTexts) {
            expect(screen.getByText(text)).toBeTruthy()
        }

        expect(container.innerHTML).not.toContain(FIRST_ANSWER)
        expect(container.innerHTML).not.toContain(SECOND_ANSWER)
        expect(container.innerHTML).not.toContain('expectedAnswer')
        expect(
            screen.queryByRole('button', {
                name: 'Unesi evaluator ključ',
            }),
        ).toBeNull()

        expect(setMockLabState(DRAFT_LAB_ID, 'Archived')).toBe(true)

        rerender(
            <TestRouter>
                <StudentLabPage
                    key="archived"
                    labId={DRAFT_LAB_ID}
                    user="student"
                />
            </TestRouter>,
        )

        const alert = await screen.findByRole('alert')

        expect(alert.textContent).toBe('Laboratorija nije dostupna')
        expect(
            screen.queryByRole('heading', {
                name: 'Osnove kontrole pristupa',
            }),
        ).toBeNull()
    })

    it('mock odbija objavu nacrta bez potpunog ključa', async () => {
        expect(setMockLabState(DRAFT_LAB_ID, 'Published')).toBe(false)

        render(
            <TestRouter>
                <StudentLabPage
                    labId={DRAFT_LAB_ID}
                    user="student"
                />
            </TestRouter>,
        )

        const alert = await screen.findByRole('alert')

        expect(alert.textContent).toBe('Laboratorija nije dostupna')
    })

    it.each(['student', 'outsider'] as const)(
        'korisnik %s ne dobija nastavničku formu',
        async user => {
            render(
                <TestRouter>
                    <LabPreviewPage
                        labId={DRAFT_LAB_ID}
                        user={user}
                    />
                </TestRouter>,
            )

            await screen.findByRole('alert')

            expect(screen.queryByRole('textbox')).toBeNull()
            expect(
                screen.queryByRole('button', {
                    name: 'Unesi evaluator ključ',
                }),
            ).toBeNull()
        },
    )

    it('odjava tokom snimanja uklanja unos, a zakasneli uspeh ga ne vraća', async () => {
        // Priprema javnih testnih podataka pre prelaska u development.
        const previewResponse = mockResponse(
            `/api/labs/${DRAFT_LAB_ID}/preview`,
            {
                headers: {
                    'X-Stub-User':
                        '11111111-1111-1111-1111-111111111111',
                },
            },
        )

        expect(previewResponse.status).toBe(200)
        vi.stubEnv('MODE', 'development')

        let finish: (response: Response) => void = () => { }
        let saveStarted = false
        const receivedHeaders: Headers[] = []

        const pendingResponse = new Promise<Response>(resolve => {
            finish = resolve
        })

        setFetcher(async (_path, init = {}) => {
            receivedHeaders.push(new Headers(init.headers))

            if (init.method === 'PUT') {
                saveStarted = true
                return pendingResponse
            }

            return previewResponse.clone()
        })

        const { rerender } = render(
            <TestRouter>
                <LabPreviewPage
                    labId={DRAFT_LAB_ID}
                    user="teacher"
                />
            </TestRouter>,
        )

        await openAndFillKeyForm()

        fireEvent.click(
            screen.getByRole('button', {
                name: 'Sačuvaj ključ',
            }),
        )

        expect(saveStarted).toBe(true)
        expect(receivedHeaders).toHaveLength(2)

        for (const headers of receivedHeaders) {
            expect(headers.has('X-Stub-User')).toBe(false)
        }

        // Režim ostaje development; menja se samo prijavljeni korisnik.
        auth.user = null

        rerender(
            <TestRouter>
                <LabPreviewPage
                    labId={DRAFT_LAB_ID}
                    user="teacher"
                />
            </TestRouter>,
        )

        await screen.findByRole('heading', { name: 'Prijava' })

        await act(async () => {
            finish(new Response(null, { status: 204 }))
        })

        expect(screen.queryByRole('textbox')).toBeNull()
        expect(
            screen.queryByText('Ključ je sačuvan. Polja su obrisana.'),
        ).toBeNull()
    })

    it.each([
        { dev: true, mode: 'development' },
        { dev: false, mode: 'production' },
    ])(
        'ne prikazuje razvojni birač u režimu $mode',
        ({ dev, mode }) => {
            vi.stubEnv('DEV', dev)
            vi.stubEnv('MODE', mode)

            render(
                <TestRouter>
                    <LabVisibilitySection />
                </TestRouter>,
            )

            expect(
                screen.queryByLabelText('Razvojni korisnik'),
            ).toBeNull()
        },
    )
})
