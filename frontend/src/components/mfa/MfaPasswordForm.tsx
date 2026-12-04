import { useState } from 'react'

type Props = {
    submitLabel: string
    busy: boolean
    secondary?: boolean
    onSubmit: (password: string) => void
}

/** #252: the current password is asked before every setup. It is cleared as soon as it is sent. */
export default function MfaPasswordForm({ submitLabel, busy, secondary, onSubmit }: Props) {
    const [password, setPassword] = useState('')

    return <form className="login-form" noValidate onSubmit={e => {
        e.preventDefault()
        onSubmit(password)
        setPassword('')
    }}>
        <div className="login-field">
            <label htmlFor="mfa-password">Current password</label>
            <input id="mfa-password" type="password" autoComplete="current-password" maxLength={128}
                value={password} onChange={e => setPassword(e.target.value)} />
        </div>
        <button type="submit" className={secondary ? 'secondary' : undefined} disabled={busy}>
            {busy ? 'Please wait...' : submitLabel}
        </button>
    </form>
}