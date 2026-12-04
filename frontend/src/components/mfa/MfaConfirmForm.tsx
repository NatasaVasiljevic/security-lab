import TotpCodeField from './TotpCodeField'

type Props = {
    title: string
    code: string
    onCodeChange: (code: string) => void
    busy: boolean
    onConfirm: () => void
}

export default function MfaConfirmForm({ title, code, onCodeChange, busy, onConfirm }: Props) {
    return <section>
        <h2>{title}</h2>
        <form className='login-form' noValidate onSubmit={e => { e.preventDefault(); onConfirm() }}>
            <TotpCodeField id='mfa-code' value={code} onChange={onCodeChange} />
            <button type='submit' disabled={busy}>{busy ? 'Please wait...' : 'Enable'}</button>
        </form>
    </section>
}