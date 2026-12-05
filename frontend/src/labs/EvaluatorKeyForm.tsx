import { useEffect, useId, useRef, useState } from 'react'
import type { SyntheticEvent } from 'react'
import { saveEvaluatorKey } from './api'
import type { LabDevUser } from './api'
import type { LabState, StudentTaskView } from './types'

type EvaluatorKeyFormProps = {
    labId: string
    labState: LabState
    tasks: StudentTaskView[]
    user: LabDevUser
    onUnauthorized: () => void
    onUnavailable: () => void
    onClosed: () => void
}

export default function EvaluatorKeyForm(
    props: EvaluatorKeyFormProps,
) {
    if (props.labState !== 'Draft') {
        return null
    }

    const formKey = JSON.stringify([
        props.labId,
        props.user,
        props.tasks.map(task => task.taskId),
    ])

    return <EvaluatorKeyFields key={formKey} {...props} />
}

function EvaluatorKeyFields({
    labId,
    tasks,
    user,
    onUnauthorized,
    onUnavailable,
    onClosed,
}: EvaluatorKeyFormProps) {
    const formId = useId()
    const active = useRef(false)
    const pending = useRef(false)
    const [answers, setAnswers] = useState<Map<string, string>>(() => new Map())
    const [saving, setSaving] = useState(false)
    const [error, setError] = useState('')
    const [saved, setSaved] = useState(false)

    useEffect(() => {
        active.current = true

        return () => {
            active.current = false
        }
    }, [])

    function changeAnswer(taskId: string, value: string) {
        setAnswers(current => new Map(current).set(taskId, value))
        setError('')
        setSaved(false)
    }

    async function handleSubmit(
        event: SyntheticEvent<HTMLFormElement>,
    ) {
        event.preventDefault()

        if (pending.current) {
            return
        }

        const inputs = tasks.map(task => ({
            taskId: task.taskId,
            expectedAnswer: answers.get(task.taskId) ?? '',
        }))

        const invalid = inputs.some(input =>
            input.expectedAnswer.trim() === '' ||
            input.expectedAnswer.length > 4096,
        )

        if (inputs.length === 0 || invalid) {
            setSaved(false)
            setError(
                'Unesite po jedan neprazan odgovor za svaki zadatak, najviše 4096 karaktera.',
            )
            return
        }

        pending.current = true
        setSaving(true)
        setError('')
        setSaved(false)

        const result = await saveEvaluatorKey(
            labId,
            { answers: inputs },
            user,
        )

        pending.current = false

        if (!active.current) {
            return
        }

        setSaving(false)

        if (result.ok) {
            setAnswers(new Map())
            setSaved(true)
            return
        }

        const status = result.error.status

        if (status === 401) {
            setAnswers(new Map())
            onUnauthorized()
            return
        }

        if (status === 403 || status === 404) {
            setAnswers(new Map())
            onUnavailable()
            return
        }

        if (status === 409) {
            setAnswers(new Map())
            onClosed()
            return
        }

        setError(result.error.message)
    }

    return (
        <section aria-labelledby={`${formId}-heading`}>
            <h3 id={`${formId}-heading`}>Evaluator ključ</h3>

            <p>
                Unesite tačan odgovor za svaki zadatak.
                Postojeći ključ se ne učitava.
            </p>

            <form onSubmit={handleSubmit}>
                <fieldset disabled={saving}>
                    <legend>Odgovori za zadatke</legend>

                    {tasks.map((task, index) => (
                        <div key={task.taskId}>
                            <label htmlFor={`${formId}-${index}`}>
                                Zadatak {task.order}: {task.prompt}
                            </label>

                            <textarea
                                id={`${formId}-${index}`}
                                value={answers.get(task.taskId) ?? ''}
                                onChange={event =>
                                    changeAnswer(
                                        task.taskId,
                                        event.target.value,
                                    )
                                }
                                maxLength={4096}
                                required
                                autoComplete="off"
                                spellCheck={false}
                                rows={3}
                            />
                        </div>
                    ))}

                    <button
                        type="submit"
                        disabled={saving || tasks.length === 0}
                    >
                        {saving ? 'Čuvanje…' : 'Sačuvaj ključ'}
                    </button>
                </fieldset>
            </form>

            {saved && (
                <p role="status">
                    Ključ je sačuvan. Polja su obrisana.
                </p>
            )}

            {error !== '' && (
                <p role="alert">{error}</p>
            )}
        </section>
    )
}