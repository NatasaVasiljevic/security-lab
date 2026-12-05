import {
    afterEach,
    beforeEach,
    describe,
    expect,
    it,
    vi,
} from 'vitest'
import {
    act,
    cleanup,
    fireEvent,
    render,
    screen,
    waitFor,
} from '@testing-library/react'
import { session, setFetcher } from '../api/http'
import EvaluatorKeyForm from './EvaluatorKeyForm'

const LAB_ID = '55555555-5555-5555-5555-555555555555'
const ANSWER = 'SYNTHETIC_FORM_ANSWER_4728'

const tasks = [
    {
        taskId: 'task-1',
        order: 1,
        prompt: 'Test pitanje',
        options: [],
    },
]

function createProps() {
    return {
        labId: LAB_ID,
        labState: 'Draft' as const,
        tasks,
        user: 'teacher' as const,
        onUnauthorized: vi.fn(),
        onUnavailable: vi.fn(),
        onClosed: vi.fn(),
    }
}

function enterAnswer(value: string = ANSWER) {
    fireEvent.change(screen.getByRole('textbox'), {
        target: { value },
    })
}

function submitForm() {
    const fieldset = screen.getByRole('group', {
        name: 'Odgovori za zadatke',
    })

    fireEvent.submit(
        fieldset.closest('form') as HTMLFormElement,
    )
}

function errorResponse(status: number): Response {
    return new Response(
        JSON.stringify({
            code: ANSWER,
            message: ANSWER,
            errors: [{ field: ANSWER, message: ANSWER }],
        }),
        {
            status,
            headers: { 'Content-Type': 'application/json' },
        },
    )
}

beforeEach(() => {
    vi.stubEnv('DEV', true)
    vi.stubEnv('MODE', 'mock')
    session.set(null)

    setFetcher(async () =>
        new Response(null, { status: 204 }),
    )
})

afterEach(() => {
    cleanup()
    vi.unstubAllEnvs()
    session.set(null)
    setFetcher((input, init) => fetch(input, init))
})

describe('Forma evaluator ključa', () => {
    it.each(['constructor', 'toString', '__proto__'])(
        'bezbedno obrađuje taskId %s, odbija nepotpun unos i prazni polja posle upisa',
        async taskId => {
            const fetcher = vi.fn(async (_path: string, _init?: RequestInit) =>
                new Response(null, { status: 204 }),
            )
            setFetcher(fetcher)

            render(
                <EvaluatorKeyForm
                    {...createProps()}
                    tasks={[
                        { ...tasks[0], taskId },
                        {
                            taskId: 'task-2',
                            order: 2,
                            prompt: 'Drugo test pitanje',
                            options: [],
                        },
                    ]}
                />,
            )

            const inputs = screen.getAllByRole('textbox') as HTMLTextAreaElement[]

            expect(inputs.map(input => input.value)).toEqual(['', ''])

            fireEvent.change(inputs[1], {
                target: { value: 'SECOND_SYNTHETIC_ANSWER' },
            })
            submitForm()

            await screen.findByRole('alert')
            expect(fetcher).not.toHaveBeenCalled()

            fireEvent.change(inputs[0], { target: { value: ANSWER } })
            submitForm()

            await screen.findByText('Ključ je sačuvan. Polja su obrisana.')

            expect(fetcher).toHaveBeenCalledTimes(1)
            const [path, init] = fetcher.mock.calls[0]
            expect(path).toBe(`/api/labs/${LAB_ID}/evaluator-key`)
            expect(init?.method).toBe('PUT')
            expect(JSON.parse(String(init?.body))).toEqual({
                answers: [
                    { taskId, expectedAnswer: ANSWER },
                    { taskId: 'task-2', expectedAnswer: 'SECOND_SYNTHETIC_ANSWER' },
                ],
            })
            expect(inputs.map(input => input.value)).toEqual(['', ''])
        },
    )
    it('počinje prazna, šalje samo PUT i briše odgovor posle uspeha', async () => {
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

        render(<EvaluatorKeyForm {...createProps()} />)

        const input = screen.getByRole('textbox') as HTMLTextAreaElement

        expect(input.value).toBe('')
        expect(requests).toHaveLength(0)

        enterAnswer()
        submitForm()

        await screen.findByText(
            'Ključ je sačuvan. Polja su obrisana.',
        )

        expect(input.value).toBe('')
        expect(requests).toEqual([
            {
                path: `/api/labs/${LAB_ID}/evaluator-key`,
                method: 'PUT',
                body: {
                    answers: [
                        {
                            taskId: 'task-1',
                            expectedAnswer: ANSWER,
                        },
                    ],
                },
            },
        ])
    })

    it('greška 400 ne prikazuje poslati odgovor ni detalje servera', async () => {
        setFetcher(async () => errorResponse(400))

        render(<EvaluatorKeyForm {...createProps()} />)

        enterAnswer()
        submitForm()

        const alert = await screen.findByRole('alert')

        expect(alert.textContent).toContain('Ključ nije ispravan')
        expect(alert.textContent).not.toContain(ANSWER)
        expect(
            screen.queryByText('Ključ je sačuvan. Polja su obrisana.'),
        ).toBeNull()
    })

    it.each([
        { status: 401, callback: 'onUnauthorized' as const },
        { status: 403, callback: 'onUnavailable' as const },
        { status: 404, callback: 'onUnavailable' as const },
        { status: 409, callback: 'onClosed' as const },
    ])(
        'za status $status briše odgovor i obaveštava ekran',
        async ({ status, callback }) => {
            setFetcher(async () => errorResponse(status))

            const props = createProps()

            render(<EvaluatorKeyForm {...props} />)

            enterAnswer()
            submitForm()

            await waitFor(() => {
                expect(props[callback]).toHaveBeenCalledTimes(1)
            })

            const input = screen.getByRole('textbox') as HTMLTextAreaElement

            expect(input.value).toBe('')
            expect(screen.queryByText(ANSWER)).toBeNull()
        },
    )

    it.each([
        { name: 'prazan odgovor', value: '   ' },
        { name: 'predugačak odgovor', value: 'x'.repeat(4097) },
    ])(
        'ne šalje zahtev za $name',
        async ({ value }) => {
            const fetcher = vi.fn(async () =>
                new Response(null, { status: 204 }),
            )
            setFetcher(fetcher)

            render(<EvaluatorKeyForm {...createProps()} />)

            enterAnswer(value)
            submitForm()

            await screen.findByRole('alert')

            expect(fetcher).not.toHaveBeenCalled()
        },
    )

    it('sprečava duplo slanje dok prvi zahtev traje', async () => {
        let finish: (response: Response) => void = () => { }

        const pendingResponse = new Promise<Response>(resolve => {
            finish = resolve
        })

        const fetcher = vi.fn(() => pendingResponse)
        setFetcher(fetcher)

        render(<EvaluatorKeyForm {...createProps()} />)

        enterAnswer()
        submitForm()
        submitForm()

        expect(fetcher).toHaveBeenCalledTimes(1)
        expect(
            (screen.getByRole('textbox') as HTMLTextAreaElement).disabled,
        ).toBe(false)

        expect(
            (screen.getByRole('group', {
                name: 'Odgovori za zadatke',
            }) as HTMLFieldSetElement).disabled,
        ).toBe(true)

        await act(async () => {
            finish(new Response(null, { status: 204 }))
        })

        await screen.findByText(
            'Ključ je sačuvan. Polja su obrisana.',
        )
    })

    it('promena laboratorije uklanja prethodni odgovor', () => {
        const props = createProps()
        const { rerender } = render(
            <EvaluatorKeyForm {...props} />,
        )

        enterAnswer()

        rerender(
            <EvaluatorKeyForm
                {...props}
                labId="66666666-6666-6666-6666-666666666666"
            />,
        )

        expect(
            (screen.getByRole('textbox') as HTMLTextAreaElement).value,
        ).toBe('')
    })

    it.each(['Published', 'Archived'] as const)(
        'ne prikazuje formu za stanje %s',
        labState => {
            render(
                <EvaluatorKeyForm
                    {...createProps()}
                    labState={labState}
                />,
            )

            expect(screen.queryByRole('textbox')).toBeNull()
            expect(
                screen.queryByRole('button', {
                    name: 'Sačuvaj ključ',
                }),
            ).toBeNull()
        },
    )
})