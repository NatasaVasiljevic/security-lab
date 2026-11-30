import LoginForm from '../components/LoginForm'
import MfaVerificationForm from '../components/MfaVerificationForm'
import { OidcFailureNotice, OidcLoginButton } from '../components/OidcLogin'

type Props = {
  onSuccess: () => boolean
  onMfaSuccess: () => Promise<void>
  onMfaRequired: () => void
  onMfaEnrollmentRequired: () => void
  mfaPending: boolean
  mfaEnrollmentRequired: boolean
  onRestart: () => void
  restarting: boolean
  restartError: string
  onLoginAttempt: () => void
  onMfaAttempt: () => void
  onSessionExpired: () => void
}

export default function LoginPage({
  onSuccess,
  onMfaSuccess,
  onMfaRequired,
  onMfaEnrollmentRequired,
  mfaPending,
  mfaEnrollmentRequired,
  onRestart,
  restarting,
  restartError,
  onLoginAttempt,
  onMfaAttempt,
  onSessionExpired
}: Props) {
  return <section className="login-page">
    <h2>Log in</h2>
    {mfaEnrollmentRequired
      ? <>
          <div aria-labelledby="mfa-enrollment-required-title">
            <h3 id="mfa-enrollment-required-title">MFA setup required</h3>
            <p role="status">Your account must be enrolled in an authenticator before you can sign in. MFA setup is not available on this screen; contact your administrator for help.</p>
          </div>
          {restartError && <p className="login-error" role="alert">{restartError}</p>}
          <button type="button" className="secondary" disabled={restarting} onClick={onRestart}>
            {restarting ? 'Restarting…' : 'Start sign-in again'}
          </button>
        </>
      : mfaPending
      ? <>
          <div aria-labelledby="mfa-pending-title">
            <h3 id="mfa-pending-title">Additional verification required</h3>
            <p role="status">Enter the code from your authenticator app to finish signing in.</p>
          </div>
          <MfaVerificationForm onSuccess={onMfaSuccess} onAttempt={onMfaAttempt} onSessionExpired={onSessionExpired} />
          {restartError && <p className="login-error" role="alert">{restartError}</p>}
          <button type="button" className="secondary" disabled={restarting} onClick={onRestart}>
            {restarting ? 'Restarting…' : 'Start sign-in again'}
          </button>
        </>
      : <>
          {restartError && <p className="login-error" role="alert">{restartError}</p>}
          <OidcFailureNotice />
          <LoginForm
            onSuccess={onSuccess}
            onMfaRequired={onMfaRequired}
            onMfaEnrollmentRequired={onMfaEnrollmentRequired}
            onLoginAttempt={onLoginAttempt}
          />
          <OidcLoginButton />
        </>}
  </section>
}
