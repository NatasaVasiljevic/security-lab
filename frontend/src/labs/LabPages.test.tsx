import {
    afterEach,
    beforeEach,
    describe,
    expect,
    it,
    vi,
} from 'vitest'
import type { ReactNode } from 'react'
import { cleanup, render, screen } from '@testing-library/react'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { session, setFetcher } from '../api/http'
import StudentLabPage from './StudentLabPage'
import LabPreviewPage from './LabPreviewPage'

const auth = vi.hoisted(() => ({
    user: { userId: 'test-user', level: 'Active' } as
        { userId: string; level: string } | null,
    isLoading: false,
}))

vi.mock('../auth/AuthContext', () => ({
    useAuth: () => ({
        user: auth.user,
        isLoading: auth.isLoading,
    }),
}))

const LAB_ID = '44444444-4444-4444-4444-444444444444'
const SECRET = 'SECRET_ANSWER_TEST_92841'

const publicView = {
    labId: LAB_ID,
    title: 'Test laboratorija',
    goal: 'Javni cilj laboratorije',
    tasks: [
        {
            taskId: 'task-1',
            order: 1,
            prompt: 'Javno pitanje',
            options: ['Opcija A', 'Opcija B'],
            expectedAnswer: SECRET,
        },
    ],
    expectedAnswer: SECRET,
}

function jsonResponse(status: number, body: unknown): Response {
    return new Response(JSON.stringify(body), {
        status,
        headers: { 'Content-Type': 'application/json' },
    })
}

function renderPage(page: ReactNode) {
    return render(
        <MemoryRouter initialEntries={['/labs']}>
            <Routes>
                <Route path="/labs" element={page} />
                <Route
                    path="/login"
                    element={<h1>Prijava</h1>}
                />
            </Routes>
        </MemoryRouter>,
    )
}

beforeEach(() => {
    vi.stubEnv('DEV', true)
    vi.stubEnv('MODE', 'mock')
    auth.user = { userId: 'test-user', level: 'Active' }
    auth.isLoading = false
    session.set(null)
})

afterEach(() => {
    cleanup()
    vi.unstubAllEnvs()
    session.set(null)
    setFetcher((input, init) => fetch(input, init))
})

const pages = [
    {
        name: 'Studentski prikaz',
        Page: StudentLabPage,
        user: 'student' as const,
        preview: false,
    },
    {
        name: 'Pregled pre objave',
        Page: LabPreviewPage,
        user: 'teacher' as const,
        preview: true,
    },
]

describe.each(pages)('$name', ({ Page, user, preview }) => {
    it('za neispravan JSON oblik prikazuje grešku bez sadržaja i forme', async () => {
        const invalidView = { ...publicView, title: SECRET, tasks: null }
        const body = preview
            ? { isPreview: true, state: 'Draft', view: invalidView }
            : invalidView
        setFetcher(async () => jsonResponse(200, body))

        const { container } = renderPage(<Page labId={LAB_ID} user={user} />)

        await screen.findByText('Server je vratio neočekivan odgovor.')

        expect(container.innerHTML).not.toContain(SECRET)
        expect(screen.queryByRole('heading', { name: 'Zadatak 1' })).toBeNull()
        expect(screen.queryByRole('button', { name: 'Unesi evaluator ključ' })).toBeNull()
    })

    it('prikazuje javni sadržaj bez dodatnog expectedAnswer', async () => {
        let responseBody: unknown = publicView

        if (preview) {
            responseBody = {
                isPreview: true,
                state: 'Draft',
                view: publicView,
            }
        }

        setFetcher(async () =>
            jsonResponse(200, responseBody),
        )

        const { container } = renderPage(
            <Page labId={LAB_ID} user={user} />,
        )

        await screen.findByRole('heading', {
            name: 'Test laboratorija',
        })

        expect(screen.getByText('Javni cilj laboratorije')).toBeTruthy()
        expect(screen.getByText('Javno pitanje')).toBeTruthy()
        expect(screen.getByText('Opcija A')).toBeTruthy()
        expect(screen.getByText('Opcija B')).toBeTruthy()

        expect(container.innerHTML).not.toContain(SECRET)
        expect(container.innerHTML).not.toContain('expectedAnswer')

        if (preview) {
            expect(screen.getByText('Pregled kao student')).toBeTruthy()
        }
    })

    it('jednako prikazuje odbijen i nepostojeći resurs', async () => {
        const results: string[] = []

        for (const status of [403, 404]) {
            setFetcher(async () =>
                jsonResponse(status, {
                    code: `internal_${status}`,
                    message: `Interni detalj ${status}`,
                }),
            )

            const { container, unmount } = renderPage(
                <Page labId={LAB_ID} user={user} />,
            )

            const alert = await screen.findByRole('alert')

            expect(alert.textContent).toBe('Laboratorija nije dostupna')
            expect(container.textContent).not.toContain('Interni detalj')
            expect(
                screen.queryByRole('heading', {
                    name: 'Test laboratorija',
                }),
            ).toBeNull()

            results.push(container.innerHTML)
            unmount()
        }

        expect(new Set(results).size).toBe(1)
    })

    it('na HTTP 401 vodi na prijavu', async () => {
        setFetcher(async () =>
            jsonResponse(401, { code: 'unauthenticated' }),
        )

        renderPage(<Page labId={LAB_ID} user={user} />)

        await screen.findByRole('heading', { name: 'Prijava' })

        expect(
            screen.queryByRole('heading', {
                name: 'Test laboratorija',
            }),
        ).toBeNull()
    })

    it('van mock režima bez prijave ne učitava laboratoriju', async () => {
        vi.stubEnv('MODE', 'development')
        auth.user = null

        const fetcher = vi.fn(async () =>
            jsonResponse(200, publicView),
        )
        setFetcher(fetcher)

        renderPage(<Page labId={LAB_ID} user={user} />)

        await screen.findByRole('heading', { name: 'Prijava' })

        expect(fetcher).not.toHaveBeenCalled()
    })
})

describe('Status i pristup formi', () => {
    it.each([
        { state: 'Draft', label: 'Nacrt', canEdit: true },
        { state: 'Published', label: 'Objavljena', canEdit: false },
        { state: 'Archived', label: 'Arhivirana', canEdit: false },
    ])(
        'prikazuje $label i odgovarajuću dostupnost unosa',
        async ({ state, label, canEdit }) => {
            setFetcher(async () =>
                jsonResponse(200, {
                    isPreview: true,
                    state,
                    view: publicView,
                }),
            )

            renderPage(
                <LabPreviewPage labId={LAB_ID} user="teacher" />,
            )

            await screen.findByText(label)

            const button = screen.queryByRole('button', {
                name: 'Unesi evaluator ključ',
            })

            expect(button !== null).toBe(canEdit)
        },
    )

    it('odbijenom studentu ne prikazuje formu ni dugme za ključ', async () => {
        setFetcher(async () =>
            jsonResponse(404, { code: 'lab_not_available' }),
        )

        renderPage(
            <LabPreviewPage labId={LAB_ID} user="student" />,
        )

        await screen.findByRole('alert')

        expect(
            screen.queryByRole('button', {
                name: 'Unesi evaluator ključ',
            }),
        ).toBeNull()
        expect(
            screen.queryByRole('heading', {
                name: 'Evaluator ključ',
            }),
        ).toBeNull()
    })
})

describe('Studentski prikaz sa LAB-06 preduslovima', () => {
    it('uz prijavljenu sesiju prikazuje javni sadržaj i nedostajući preduslov', async () => {
        vi.stubEnv('MODE', 'development')

        setFetcher(async path => {
            if (path === `/api/labs/${LAB_ID}/student-view`) {
                return jsonResponse(200, publicView)
            }

            if (path === `/api/laboratories/${LAB_ID}/access`) {
                return jsonResponse(200, {
                    isUnlocked: false,
                    missingPrerequisites: ['lab-prerequisite'],
                })
            }

            if (path === '/api/catalog/lab-prerequisite') {
                return jsonResponse(200, {
                    title: 'Preduslov iz LAB-06',
                })
            }

            return jsonResponse(404, {})
        })

        renderPage(
            <StudentLabPage labId={LAB_ID} user="student" />,
        )

        await screen.findByRole('heading', {
            name: 'Test laboratorija',
        })
        await screen.findByText('Preduslov iz LAB-06')

        expect(
            screen.getByRole('heading', {
                name: 'Šta treba prvo da završiš',
            }),
        ).toBeTruthy()
        expect(
            screen.queryByRole('button', {
                name: 'Unesi evaluator ključ',
            }),
        ).toBeNull()
    })
})