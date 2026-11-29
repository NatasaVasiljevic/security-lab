import LoginForm from '../components/LoginForm'
import MfaVerificationForm from '../components/MfaVerificationForm'
import { OidcFailureNotice, OidcLoginButton } from '../components/OidcLogin'

type Props = {
  onSuccess: () => boolean
  onMfaRequired: () => void
  mfaPending: boolean
  onRestart: () => void
}

export default function LoginPage({ onSuccess, onMfaRequired, mfaPending, onRestart }: Props) {
  return <section className="login-page">
    <h2>Log in</h2>
    {mfaPending
      ? <>
          <section aria-labelledby="mfa-pending-title">
            <h3 id="mfa-pending-title">Additional verification required</h3>
            <p role="status">Enter the code from your authenticator app to finish signing in.</p>
          </section>
          <MfaVerificationForm onSuccess={onSuccess} />
          <button type="button" className="secondary" onClick={onRestart}>Start sign-in again</button>
        </>
      : <>
          <OidcFailureNotice />
          <LoginForm onSuccess={onSuccess} onMfaRequired={onMfaRequired} />
          <OidcLoginButton />
        </>}
  </section>
}
