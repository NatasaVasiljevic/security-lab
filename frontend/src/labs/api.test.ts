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

const task = {
    taskId: 'task-1',
    order: 1,
    prompt: 'Javno pitanje',
    options: ['Opcija A'],
}

const invalidViews = [
    { name: 'null umesto laboratorije', body: null },
    { name: 'null umesto liste zadataka', body: { ...view, tasks: null } },
    { name: 'objekat umesto liste zadataka', body: { ...view, tasks: {} } },
    { name: 'null zadatak', body: { ...view, tasks: [null] } },
    {
        name: 'null umesto opcija',
        body: { ...view, tasks: [{ ...task, options: null }] },
    },
    {
        name: 'opcija koja nije tekst',
        body: { ...view, tasks: [{ ...task, options: [42] }] },
    },
    {
        name: 'redosled koji nije broj',
        body: { ...view, tasks: [{ ...task, order: '1' }] },
    },
    { name: 'naslov koji nije tekst', body: { ...view, title: {} } },
]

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
    {
        name: 'Studentski API',
        load: getStudentLab,
        wrap: (body: unknown) => body,
    },
    {
        name: 'Preview API',
        load: getLabPreview,
        wrap: (body: unknown) => ({ ...preview, view: body }),
    },
]

describe.each(endpoints)('$name', ({ load, wrap }) => {
    it('prihvata javni zadatak i izostavlja dodatna polja nepoznata klijentu', async () => {
        const body = wrap({
            ...view,
            tasks: [{ ...task, futureField: true }],
            futureField: 'novo polje servera',
        })
        setFetcher(async () => jsonResponse(200, body))

        expect(await load(LAB_ID, 'teacher')).toStrictEqual({
            ok: true,
            data: wrap({ ...view, tasks: [task] }),
        })
    })

    it('kopira samo javna polja, bez evaluator podataka i deljenih referenci', async () => {
        const sourceView = {
            ...view,
            expectedAnswer: TEST_ANSWER,
            privateMetadata: { secret: TEST_ANSWER },
            tasks: [{
                ...task,
                options: [...task.options],
                expectedAnswer: TEST_ANSWER,
                privateMetadata: { secret: TEST_ANSWER },
            }],
        }
        const body = {
            ...(wrap(sourceView) as Record<string, unknown>),
            envelopeSecret: TEST_ANSWER,
        }
        const response = jsonResponse(200, body)
        vi.spyOn(response, 'json').mockResolvedValue(body)
        setFetcher(async () => response)

        const result = await load(LAB_ID, 'teacher')
        const expected = {
            ok: true,
            data: wrap({ ...view, tasks: [task] }),
        }

        expect(result).toStrictEqual(expected)
        expect(JSON.stringify(result)).not.toContain(TEST_ANSWER)
        expect(body.envelopeSecret).toBe(TEST_ANSWER)
        expect(sourceView.tasks[0].expectedAnswer).toBe(TEST_ANSWER)

        if (result.ok) {
            const copiedView = 'view' in result.data ? result.data.view : result.data

            expect(result.data).not.toBe(body)
            expect(copiedView).not.toBe(sourceView)
            expect(copiedView.tasks).not.toBe(sourceView.tasks)
            expect(copiedView.tasks[0]).not.toBe(sourceView.tasks[0])
            expect(copiedView.tasks[0].options).not.toBe(sourceView.tasks[0].options)

            sourceView.tasks[0].prompt = 'Naknadno izmenjeno pitanje'
            sourceView.tasks[0].options.push(TEST_ANSWER)

            expect(result).toStrictEqual(expected)
        }
    })

    it.each(invalidViews)(
        'odbija neispravan odgovor: $name',
        async ({ body }) => {
            setFetcher(async () => jsonResponse(200, wrap(body)))

            const result = await load(LAB_ID, 'teacher')

            expect(result).toEqual({
                ok: false,
                error: {
                    status: 0,
                    code: 'invalid_response',
                    message: 'Server je vratio neočekivan odgovor.',
                },
            })
        },
    )

    it('odbija 204 bez podataka potrebnih za prikaz', async () => {
        setFetcher(async () => new Response(null, { status: 204 }))

        const result = await load(LAB_ID, 'teacher')

        expect(result.ok).toBe(false)
        if (!result.ok) {
            expect(result.error.code).toBe('invalid_response')
        }
    })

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
    it.each([
        { name: 'null odgovor', body: null },
        { name: 'nepoznato stanje', body: { ...preview, state: 'Deleted' } },
        { name: 'nedostajuće stanje', body: { isPreview: true, view } },
        { name: 'neispravna preview oznaka', body: { ...preview, isPreview: 'true' } },
    ])('odbija odgovor: $name', async ({ body }) => {
        setFetcher(async () => jsonResponse(200, body))

        const result = await getLabPreview(LAB_ID, 'teacher')

        expect(result.ok).toBe(false)
        if (!result.ok) {
            expect(result.error.code).toBe('invalid_response')
            expect(result.error.message).toBe('Server je vratio neočekivan odgovor.')
        }
    })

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