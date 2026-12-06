import { SubmitEvent, useEffect, useRef, useState } from 'react'
import { useAuth } from '../../auth/AuthContext'
import { apiFetch } from '../../auth/apiClient'
import { generateBackupCodes } from '../../api/backupCodes'
import { BACKUP_CODE_MESSAGES } from './backupCodeMessages'

type Props = {
    onClose: () => void
}

export default function BackupCodesPanel({ onClose }: Props) {
    const { request } = useAuth()
    const [password, setPassword] = useState('')
    const [confirmed, setConfirmed] = useState(false)
    const [codes, setCodes] = useState<readonly string[]>([])
    const [busy, setBusy] = useState(false)
    const [error, setError] = useState('')
    const [copyStatus, setCopyStatus] = useState('')

    const pending = useRef<AbortController | undefined>(undefined)
    const copyRevision = useRef(0)

    useEffect(() => {
        const clearSecrets = () => {
            pending.current?.abort()
            pending.current = undefined
            copyRevision.current += 1
            setPassword('')
            setConfirmed(false)
            setCodes([])
            setBusy(false)
            setError('')
            setCopyStatus('')
        }

        window.addEventListener('pagehide', clearSecrets)

        return () => {
            window.removeEventListener('pagehide', clearSecrets)
            pending.current?.abort()
            pending.current = undefined
            copyRevision.current += 1
        }
    }, [])

    const close = () => {
        pending.current?.abort()
        pending.current = undefined
        copyRevision.current += 1
        setPassword('')
        setConfirmed(false)
        setCodes([])
        setError('')
        setCopyStatus('')
        setBusy(false)
        onClose()
    }

    const handleSubmit = async (event: SubmitEvent<HTMLFormElement>) => {
        event.preventDefault()

        if (
            pending.current ||
            !confirmed ||
            !password.trim() ||
            password.length > 128 ||
            codes.length > 0
        ) {
            return
        }

        const controller = new AbortController()

        pending.current = controller
        setBusy(true)
        setError('')
        setCopyStatus('')
        setPassword('')
        setConfirmed(false)

        try {
            const outcome = await generateBackupCodes(
                password,
                request,
                apiFetch,
                controller.signal,
            )

            if (pending.current !== controller) return

            if (outcome.kind === 'generated') {
                setCodes(outcome.codes)
            } else {
                setError(BACKUP_CODE_MESSAGES[outcome.kind])
            }
        } finally {
            if (pending.current === controller) {
                pending.current = undefined
                setBusy(false)
            }
        }
    }

    const copyCodes = async () => {
        if (codes.length === 0) return

        const revision = ++copyRevision.current

        if (!navigator.clipboard?.writeText) {
            setCopyStatus('Clipboard is unavailable. Save the codes manually.')
            return
        }

        try {
            await navigator.clipboard.writeText(codes.join('\n'))

            if (copyRevision.current === revision) {
                setCopyStatus('Codes copied. Keep them somewhere secure.')
            }
        } catch {
            if (copyRevision.current === revision) {
                setCopyStatus('Copying failed. Save the codes manually.')
            }
        }
    }

    return <section aria-labelledby="backup-codes-title">
        <h2 id="backup-codes-title">Recovery codes</h2>

        {codes.length === 0 ? <>
            <p>
                Backup codes let you sign in when you cannot access
                your authenticator app. Each code can be used only once.
            </p>

            <p className="alert alert-warn">
                Generating new codes invalidates all previously unused
                backup codes. Two-factor authentication must be enabled.
            </p>

            <form className="login-form" onSubmit={handleSubmit}>
                <div className="login-field">
                    <label htmlFor="backup-codes-password">
                        Current password
                    </label>
                    <input
                        id="backup-codes-password"
                        type="password"
                        autoComplete="current-password"
                        maxLength={128}
                        required
                        disabled={busy}
                        value={password}
                        onChange={event => setPassword(event.target.value)}
                    />
                </div>

                <label>
                    <input
                        type="checkbox"
                        checked={confirmed}
                        disabled={busy}
                        onChange={event => setConfirmed(event.target.checked)}
                    />
                    {' '}I understand that previous unused codes will be invalidated.
                </label>

                <button
                    type="submit"
                    disabled={busy || !confirmed || !password.trim()}
                >
                    {busy ? 'Generating...' : 'Generate new backup codes'}
                </button>
            </form>
        </> : <>
            <p className="alert alert-warn" role="status">
                Save these codes now. They will not be displayed again
                after you leave this screen.
            </p>

            <ul className="backup-code-list" aria-label="Generated backup codes">
                {codes.map(code => <li key={code}>
                    <code>{code}</code>
                </li>)}
            </ul>

            <button
                type="button"
                className="secondary"
                onClick={() => void copyCodes()}
            >
                Copy all codes
            </button>

            {copyStatus && <p role="status">{copyStatus}</p>}

            <p>Do not share these codes with anyone.</p>
        </>}

        {error && <p className="login-error" role="alert">{error}</p>}

        <button
            type="button"
            className="secondary"
            disabled={busy}
            onClick={close}
        >
            {codes.length > 0 ? 'Done - hide codes' : 'Back'}
        </button>
    </section>
}