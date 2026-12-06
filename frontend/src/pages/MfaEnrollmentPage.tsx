import { useEffect, useRef, useState } from 'react'
import BackupCodesPanel from '../components/mfa/BackupCodesPanel'
import MfaConfirmForm from "../components/mfa/MfaConfirmForm"
import MfaPasswordForm from "../components/mfa/MfaPasswordForm"
import MfaSetupKey from "../components/mfa/MfaSetupKey"
import { MFA_MESSAGES } from "../components/mfa/mfaMessages"
import { useMfaEnrollment } from "../hooks/useMfaEnrollment"
import '../components/mfa/mfa.css'

export default function MfaEnrollmentPage() {
    const { stage, code, setCode, error, busy, start, confirm } = useMfaEnrollment()
    const confirming = stage.name === 'setup' || stage.name === 'pending'
    const stageMessage = useRef<HTMLParagraphElement>(null)
    const [showBackupCodes, setShowBackupCodes] = useState(false)

    useEffect(() => {
        if (stage.name === 'pending' || stage.name === 'enabled' || stage.name === 'already_enabled') {
            stageMessage.current?.focus()
        }
    }, [stage.name])
        if (showBackupCodes) {
        return <main className="card mfa-page">
            <h1>MFA backup codes</h1>
            <BackupCodesPanel
                onClose={() => setShowBackupCodes(false)}
            />
        </main>
    }

    return <main className="card mfa-page">
        <h1>Two-factor authentication</h1>

        {stage.name === 'intro' && <>
            <p>Protect your account with a code from an authenticator app, in addition to your password.</p>
            <MfaPasswordForm submitLabel="Start setup" busy={busy} onSubmit={password => void start(password)} />
        </>}

        {stage.name === 'setup' && <MfaSetupKey setup={stage.setup} />}
        {stage.name === 'pending' && <p ref={stageMessage} tabIndex={-1} className="alert alert-warn" role="status">{MFA_MESSAGES.pending}</p>}

        {confirming &&
            <MfaConfirmForm
                title={stage.name === 'setup' ? '2. Confirm the code' : 'Confirm the code'}
                code={code} onCodeChange={setCode} busy={busy} onConfirm={() => void confirm()} />}

        {error && <p className="login-error" role="alert">{MFA_MESSAGES[error.kind]}</p>}

        {confirming && <>
            <p>To start the setup again, enter your password.</p>
            <MfaPasswordForm submitLabel="Start again" secondary busy={busy}
                onSubmit={password => void start(password)} />
        </>}

        {stage.name === 'enabled' && <p ref={stageMessage} tabIndex={-1} className="alert alert-ok" role="status">{MFA_MESSAGES.enabled}</p>}
        {stage.name === 'already_enabled' && <p ref={stageMessage} tabIndex={-1} role="status">{MFA_MESSAGES.alreadyEnabled}</p>}
                {(stage.name === 'intro' ||
            stage.name === 'enabled' ||
            stage.name === 'already_enabled') && (
            <button
                type="button"
                className="secondary"
                disabled={busy}
                onClick={() => setShowBackupCodes(true)}
            >
                Manage backup codes
            </button>
        )}
    </main>
}