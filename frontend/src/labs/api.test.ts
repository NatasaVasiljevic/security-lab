import {
    afterEach,
    beforeEach,
    describe,
    expect,
    it,
    vi,
} from 'vitest'
import { session, setFetcher } from '../api/http'
import {
    getLabPreview,
    getStudentLab,
    LAB_UNAVAILABLE_MESSAGE,
    saveEvaluatorKey,
} from './api'

const LAB_ID = '44444444-4444-4444-4444-444444444444'
const TEACHER_ID = '11111111-1111-1111-1111-111111111111'
const TEST_ANSWER = 'SYNTHETIC_TEST_ANSWER_8472'

const view = {
    labId: LAB_ID,
    title: 'Test laboratorija',
    goal: 'Test cilj',
    tasks: [],
}

const preview = {
    isPreview: true,
    state: 'Draft',
    view,
}

const keyRequest = {
    answers: [
        {
            taskId: 'task-1',
            expectedAnswer: TEST_ANSWER,
        },
    ],
}

function jsonResponse(status: number, body: unknown): Response {
    return new Response(JSON.stringify(body), {
        status,
        headers: { 'Content-Type': 'application/json' },
    })
}

beforeEach(() => {
    vi.stubEnv('DEV', true)
    vi.stubEnv('MODE', 'mock')
    session.set(null)
})

afterEach(() => {
    vi.unstubAllEnvs()
    session.set(null)
    setFetcher((input, init) => fetch(input, init))
})

const endpoints = [
    { name: 'Studentski API', load: getStudentLab },
    { name: 'Preview API', load: getLabPreview },
]

describe.each(endpoints)('$name', ({ load }) => {
    it('šalje razvojni identitet u mock režimu', async () => {
        const headers: Headers[] = []

        setFetcher(async (input, init = {}) => {
            headers.push(new Headers(init.headers))

            if (input.endsWith('/preview')) {
                return jsonResponse(200, preview)
            }

            return jsonResponse(200, view)
        })

        const result = await load(LAB_ID, 'teacher')

        expect(result.ok).toBe(true)
        expect(headers).toHaveLength(1)
        expect(headers[0].get('X-Stub-User')).toBe(TEACHER_ID)
    })

    it.each([
        { dev: true, mode: 'development' },
        { dev: false, mode: 'production' },
        { dev: false, mode: 'mock' },
    ])(
        'izostavlja razvojni identitet za DEV=$dev, MODE=$mode',
        async ({ dev, mode }) => {
            vi.stubEnv('DEV', dev)
            vi.stubEnv('MODE', mode)

            const headers: Headers[] = []

            setFetcher(async (input, init = {}) => {
                headers.push(new Headers(init.headers))

                if (input.endsWith('/preview')) {
                    return jsonResponse(200, preview)
                }

                return jsonResponse(200, view)
            })

            const result = await load(LAB_ID, 'teacher')

            expect(result.ok).toBe(true)
            expect(headers).toHaveLength(1)
            expect(headers[0].has('X-Stub-User')).toBe(false)
        },
    )

    it('čuva status 401 radi odlaska na prijavu', async () => {
        setFetcher(async () =>
            jsonResponse(401, { code: 'unauthenticated' }),
        )

        const result = await load(LAB_ID, 'student')

        expect(result.ok).toBe(false)

        if (!result.ok) {
            expect(result.error.status).toBe(401)
            expect(result.error.code).toBe('unauthenticated')
        }
    })

    it.each([403, 404])(
        'za status %i vraća istu poruku o nedostupnosti',
        async status => {
            setFetcher(async () =>
                jsonResponse(status, {
                    message: 'Interna poruka koja se ne prikazuje.',
                }),
            )

            const result = await load(LAB_ID, 'student')

            expect(result).toEqual({
                ok: false,
                error: {
                    status: 404,
                    code: 'lab_unavailable',
                    message: LAB_UNAVAILABLE_MESSAGE,
                },
            })
        },
    )
})

describe('Preview odgovor', () => {
    it('zadržava status i javni prikaz laboratorije', async () => {
        setFetcher(async () => jsonResponse(200, preview))

        const result = await getLabPreview(LAB_ID, 'teacher')

        expect(result).toEqual({
            ok: true,
            data: preview,
        })
    })
})

describe('Upis evaluator ključa', () => {
    it('šalje samo PUT i prihvata 204 bez tela', async () => {
        const requests: {
            path: string
            method: string
            body: unknown
        }[] = []

        setFetcher(async (path, init = {}) => {
            requests.push({
                path,
                method: init.method || 'GET',
                body: JSON.parse(String(init.body)),
            })

            return new Response(null, { status: 204 })
        })

        const result = await saveEvaluatorKey(
            LAB_ID,
            keyRequest,
            'teacher',
        )

        expect(result).toEqual({
            ok: true,
            data: undefined,
        })
        expect(requests).toEqual([
            {
                path: `/api/labs/${LAB_ID}/evaluator-key`,
                method: 'PUT',
                body: keyRequest,
            },
        ])
    })

    it.each([400, 409, 500])(
        'greška %i ne vraća poslati odgovor ni detalje servera',
        async status => {
            setFetcher(async () =>
                jsonResponse(status, {
                    code: TEST_ANSWER,
                    message: TEST_ANSWER,
                    errors: [
                        {
                            field: TEST_ANSWER,
                            message: TEST_ANSWER,
                        },
                    ],
                }),
            )

            const result = await saveEvaluatorKey(
                LAB_ID,
                keyRequest,
                'teacher',
            )

            expect(result.ok).toBe(false)
            expect(JSON.stringify(result)).not.toContain(TEST_ANSWER)

            if (!result.ok) {
                expect(result.error.status).toBe(status)
                expect(result.error.message.length).toBeGreaterThan(0)
            }
        },
    )

    it.each([
        { status: 401, expected: 401 },
        { status: 403, expected: 404 },
        { status: 404, expected: 404 },
    ])(
        'čuva bezbedan ishod pristupa za status $status',
        async ({ status, expected }) => {
            setFetcher(async () =>
                jsonResponse(status, { message: TEST_ANSWER }),
            )

            const result = await saveEvaluatorKey(
                LAB_ID,
                keyRequest,
                'teacher',
            )

            expect(result.ok).toBe(false)
            expect(JSON.stringify(result)).not.toContain(TEST_ANSWER)

            if (!result.ok) {
                expect(result.error.status).toBe(expected)
            }
        },
    )

    it('kodira ID laboratorije u putanji', async () => {
        let receivedPath = ''

        setFetcher(async path => {
            receivedPath = path
            return new Response(null, { status: 204 })
        })

        await saveEvaluatorKey('lab/id #1', keyRequest, 'teacher')

        expect(receivedPath).toBe(
            `/api/labs/${encodeURIComponent('lab/id #1')}/evaluator-key`,
        )
    })
})