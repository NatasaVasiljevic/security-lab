import LoginForm from '../components/LoginForm'
import { OidcFailureNotice, OidcLoginButton } from '../components/OidcLogin'

type Props = {
  onSuccess: () => boolean
  onMfaRequired: () => void
  mfaPending: boolean
}

export default function LoginPage({ onSuccess, onMfaRequired, mfaPending }: Props) {
  return <section className="login-page">
    <h2>Log in</h2>
    {mfaPending
      ? <section aria-labelledby="mfa-pending-title" role="status">
          <h3 id="mfa-pending-title">Additional verification required</h3>
          <p>Enter the code from your authenticator app to finish signing in.</p>
        </section>
      : <>
          <OidcFailureNotice />
          <LoginForm onSuccess={onSuccess} onMfaRequired={onMfaRequired} />
          <OidcLoginButton />
        </>}
  </section>
}
