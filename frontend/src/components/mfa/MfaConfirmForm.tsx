import TotpCodeField from './TotpCodeField'
import { MFA_MESSAGES } from './mfaMessages'
import type { MfaError } from '../../hooks/useMfaEnrollment'

type Props = {
    title: string
    code: string
    onCodeChange: (code: string) => void
    error: MfaError | null
    busy: boolean
    onConfirm: () => void
    onStartAgain: () => void
}

export default function MfaConfirmForm({ title, code, onCodeChange, error, busy, onConfirm, onStartAgain }: Props) {
    return <section>
        <h2>{title}</h2>
        <form className='login-form' noValidate onSubmit={e => { e.preventDefault(); onConfirm() }}>
            <TotpCodeField id='mfa-code' value={code} onChange={onCodeChange} />
            {error && <p className="login-error" role="alert">{MFA_MESSAGES[error.kind]}</p>}
            <button type='submit' disabled={busy}>{busy ? 'Please wait...' : 'Enable'}</button>
        </form>
        <button type='button' className='secondary' disabled={busy} onClick={onStartAgain}>
            Start again
        </button>
    </section>
}