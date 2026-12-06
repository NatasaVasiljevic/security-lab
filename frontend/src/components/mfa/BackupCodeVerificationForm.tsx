import { SubmitEvent, useEffect, useRef, useState } from 'react'
import {
    BACKUP_CODE_LENGTH,
    isValidBackupCode,
    normalizeBackupCode,
    verifyBackupCode,
} from '../../api/backupCodes'
import type { MfaVerificationProps } from '../MfaVerificationForm'
import { BACKUP_CODE_MESSAGES } from './backupCodeMessages'

export default function BackupCodeVerificationForm({
    onSuccess,
    onAttempt,
    onSessionExpired,
    onVerifyingChange,
    error,
    onErrorChange,
    verifying,
}: MfaVerificationProps) {
    const [code, setCode] = useState('')
    const [loading, setLoading] = useState(false)

    const pending = useRef<AbortController | undefined>(undefined)

    const disabled = loading || verifying
    const valid = isValidBackupCode(normalizeBackupCode(code))

    useEffect(() => {
        return () => {
            pending.current?.abort()
            pending.current = undefined
        }
    }, [])

    const handleSubmit = async (event: SubmitEvent<HTMLFormElement>) => {
        event.preventDefault()

        if (pending.current || verifying || !valid) return

        const controller = new AbortController()

        pending.current = controller
        setLoading(true)
        setCode('')
        onErrorChange('')
        onVerifyingChange(true)
        onAttempt()

        try {
            const outcome = await verifyBackupCode(
                code,
                undefined,
                controller.signal,
            )

            if (pending.current !== controller) return

            switch (outcome.kind) {
                case 'verified':
                    await onSuccess()
                    break

                case 'session_expired':
                    onSessionExpired()
                    break

                default:
                    onErrorChange(BACKUP_CODE_MESSAGES[outcome.kind])
            }
        } catch {
            if (pending.current === controller) {
                onErrorChange(BACKUP_CODE_MESSAGES.error)
            }
        } finally {
            if (pending.current === controller) {
                pending.current = undefined
                setLoading(false)
                onVerifyingChange(false)
            }
        }
    }

    return <form className="login-form" onSubmit={handleSubmit}>
        <p>Enter one of your unused MFA backup codes.</p>

        <div className="login-field">
            <label htmlFor="mfa-backup-code">Backup code:</label>

            <input
                id="mfa-backup-code"
                type="password"
                autoComplete="off"
                autoCapitalize="characters"
                spellCheck={false}
                maxLength={BACKUP_CODE_LENGTH}
                required
                autoFocus
                disabled={disabled}
                value={code}
                aria-invalid={error !== '' || undefined}
                onChange={event => {
                    setCode(event.target.value)
                    onErrorChange('')
                }}
            />
        </div>

        {error && <p className="login-error" role="alert">{error}</p>}

        <button type="submit" disabled={disabled || !valid}>
            {disabled ? 'Verifying...' : 'Verify backup code'}
        </button>
    </form>
}