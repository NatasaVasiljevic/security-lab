import { useCallback, useEffect, useState } from 'react'
import {
    Navigate,
    useLocation,
    useNavigate,
} from 'react-router-dom'
import { useAuth } from '../auth/AuthContext'
import {
    getLabPreview,
    LAB_UNAVAILABLE_MESSAGE,
} from './api'
import type { LabDevUser } from './api'
import type { LabPreviewResponse, LabState } from './types'
import LabContent from './LabContent'
import EvaluatorKeyForm from './EvaluatorKeyForm'

type LabPreviewPageProps = {
    labId: string
    user: LabDevUser
}

type PreviewState =
    | { status: 'loading' }
    | { status: 'success'; preview: LabPreviewResponse }
    | { status: 'error'; message: string }

const STATE_LABELS: Record<LabState, string> = {
    Draft: 'Nacrt',
    Published: 'Objavljena',
    Archived: 'Arhivirana',
}

const KEY_CLOSED_MESSAGE =
    'Laboratorija je objavljena ili arhivirana. Ključ se više ne može menjati.'

export default function LabPreviewPage({
    labId,
    user,
}: LabPreviewPageProps) {
    const navigate = useNavigate()
    const location = useLocation()
    const { user: sessionUser, isLoading } = useAuth()
    const returnPath = location.pathname + location.search

    const mockMode =
        import.meta.env.DEV &&
        import.meta.env.MODE === 'mock'

    const handleUnauthorized = useCallback(() => {
        navigate('/login', {
            replace: true,
            state: { from: returnPath },
        })
    }, [navigate, returnPath])

    if (!mockMode && isLoading) {
        return <p role="status">Provera prijave…</p>
    }

    if (!mockMode && sessionUser === null) {
        return (
            <Navigate
                to="/login"
                replace
                state={{ from: returnPath }}
            />
        )
    }

    let sessionKey = 'mock'

    if (!mockMode && sessionUser !== null) {
        sessionKey = sessionUser.userId
    }

    return (
        <PreviewContent
            key={JSON.stringify([labId, user, sessionKey])}
            labId={labId}
            user={user}
            onUnauthorized={handleUnauthorized}
        />
    )
}

type PreviewContentProps = LabPreviewPageProps & {
    onUnauthorized: () => void
}

function PreviewContent({
    labId,
    user,
    onUnauthorized,
}: PreviewContentProps) {
    const [state, setState] = useState<PreviewState>({
        status: 'loading',
    })
    const [showKeyForm, setShowKeyForm] = useState(false)
    const [keyLocked, setKeyLocked] = useState(false)
    const [notice, setNotice] = useState('')
    const [reloadVersion, setReloadVersion] = useState(0)

    useEffect(() => {
        let active = true

        setState({ status: 'loading' })
        setShowKeyForm(false)

        async function loadPreview() {
            const result = await getLabPreview(labId, user)

            if (!active) {
                return
            }

            if (result.ok) {
                setState({
                    status: 'success',
                    preview: result.data,
                })
                return
            }

            setState({
                status: 'error',
                message: result.error.message,
            })

            if (result.error.status === 401) {
                onUnauthorized()
            }
        }

        void loadPreview()

        return () => {
            active = false
        }
    }, [labId, user, onUnauthorized, reloadVersion])

    function handleUnavailable() {
        setShowKeyForm(false)
        setNotice('')
        setState({
            status: 'error',
            message: LAB_UNAVAILABLE_MESSAGE,
        })
    }

    function handleClosed() {
        setShowKeyForm(false)
        setKeyLocked(true)
        setNotice(KEY_CLOSED_MESSAGE)
        setState({ status: 'loading' })
        setReloadVersion(current => current + 1)
    }

    return (
        <section
            className="card"
            aria-label="Pregled laboratorije pre objave"
        >
            <div className="lab-preview-banner">
                <strong>Pregled kao student</strong>
            </div>

            {notice !== '' && (
                <p role="alert">{notice}</p>
            )}

            {state.status === 'loading' && (
                <p role="status">Učitavanje laboratorije…</p>
            )}

            {state.status === 'error' && (
                <p role="alert">{state.message}</p>
            )}

            {state.status === 'success' && (
                <>
                    <p>
                        Status laboratorije:{' '}
                        <strong>
                            {STATE_LABELS[state.preview.state]}
                        </strong>
                    </p>

                    <LabContent lab={state.preview.view} />

                    {state.preview.state === 'Draft' && !keyLocked && (
                        <>
                            <button
                                type="button"
                                aria-expanded={showKeyForm}
                                onClick={() =>
                                    setShowKeyForm(current => !current)
                                }
                            >
                                {showKeyForm
                                    ? 'Zatvori unos ključa'
                                    : 'Unesi evaluator ključ'}
                            </button>

                            {showKeyForm && (
                                <EvaluatorKeyForm
                                    labId={labId}
                                    labState={state.preview.state}
                                    tasks={state.preview.view.tasks}
                                    user={user}
                                    onUnauthorized={onUnauthorized}
                                    onUnavailable={handleUnavailable}
                                    onClosed={handleClosed}
                                />
                            )}
                        </>
                    )}
                </>
            )}
        </section>
    )
}