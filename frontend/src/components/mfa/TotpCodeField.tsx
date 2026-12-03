export const TOTP_CODE_LENGTH = 6

type Props = {
    id: string
    value: string
    onChange: (code: string) => void
}

/** The 6-digit code from an authenticator app. Spaces and other characters from a paste are dropped. */
export default function TotpCodeField({ id, value, onChange }: Props) {
    return <div className="login-field">
        <label htmlFor={id}>6-digit code</label>
        <input
            id={id}
            type="text"
            inputMode="numeric"
            autoComplete="one-time-code"
            value={value}
            onChange={e => onChange(e.target.value.replace(/\D/g, '').slice(0, TOTP_CODE_LENGTH))}
        />
    </div>
}