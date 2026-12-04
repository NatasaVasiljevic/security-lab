import LoginForm from '../components/LoginForm'
import MfaVerificationForm from '../components/MfaVerificationForm'
import RequiredMfaEnrollment from '../components/mfa/RequiredMfaEnrollment'
import { MFA_MESSAGES } from '../components/mfa/mfaMessages'
import { OidcFailureNotice, OidcLoginButton } from '../components/OidcLogin'
import { useOidcMfaRedirect } from '../hooks/useOidcMfaRedirect'

type Props = {
  onSuccess: () => boolean
  onMfaSuccess: () => Promise<void>
  onMfaRequired: (enrolled?: boolean) => void
  onMfaEnrollmentRequired: () => void
  mfaPending: boolean
  mfaEnrollmentRequired: boolean
  mfaEnrolled: boolean
  onRestart: () => void
  restarting: boolean
  sessionExpired?: boolean
  signInError: string
  onLoginAttempt: () => void
  onMfaAttempt: () => void
  onSessionExpired: () => void
  verifying: boolean
  onVerifyingChange: (verifying: boolean) => void
  mfaError: string
  onMfaErrorChange: (error: string) => void
}

export default function LoginPage({
  onSuccess,
  onMfaSuccess,
  onMfaRequired,
  onMfaEnrollmentRequired,
  mfaPending,
  mfaEnrollmentRequired,
  mfaEnrolled,
  onRestart,
  restarting,
  sessionExpired: showSessionExpiredNotice,
  signInError,
  onLoginAttempt,
  onMfaAttempt,
  onSessionExpired,
  verifying,
  onVerifyingChange,
  mfaError,
  onMfaErrorChange
}: Props) {
  // #435: after an OIDC login the backend picks the MFA step through `?mfa=`; the existing steps then take over.
  const oidcMfa = useOidcMfaRedirect({
    inMfaStep: mfaPending || mfaEnrollmentRequired,
    onEnroll: onMfaEnrollmentRequired,
    onVerify: onMfaRequired,
  })
  // Every way out of the MFA step removes `?mfa=` first, so a refresh or Back does not reopen it.
  const mfaSucceeded = async () => {
    oidcMfa.clear()
    await onMfaSuccess()
  }
  const sessionExpired = () => {
    oidcMfa.clear()
    onSessionExpired()
  }
  const restart = () => {
    oidcMfa.clear()
    onRestart()
  }

  return <section className="login-page">
    <h2>Log in</h2>
    {mfaEnrollmentRequired
      ? <RequiredMfaEnrollment
          onEnrolled={() => onMfaRequired(true)}
          onAlreadyEnabled={() => onMfaRequired()}
          onSessionExpired={sessionExpired}
          onRestart={restart}
          restarting={restarting}
          signInError={signInError}
        />
      : mfaPending
      ? <>
          <div role="group" aria-labelledby="mfa-pending-title">
            <h3 id="mfa-pending-title">Additional verification required</h3>
            <p role="status">Enter the code from your authenticator app to finish signing in.</p>
            {mfaEnrolled && <p role="status">{MFA_MESSAGES.verificationAfterEnrollment}</p>}
          </div>
          <MfaVerificationForm
            onSuccess={mfaSucceeded}
            onAttempt={onMfaAttempt}
            onSessionExpired={sessionExpired}
            onVerifyingChange={onVerifyingChange}
            error={mfaError}
            onErrorChange={onMfaErrorChange}
            verifying={verifying}
          />
          {signInError && <p className="login-error" role="alert">{signInError}</p>}
          <button type="button" className="secondary" disabled={restarting || verifying} onClick={restart}>
            {restarting ? 'Restarting...' : 'Start sign-in again'}
          </button>
        </>
      : <>
          {showSessionExpiredNotice && <p className="alert alert-warn feedback-notice login-session-notice" role="alert" lang="sr-Latn">
            <strong>Sesija je istekla.</strong>{' '}Prijavite se ponovo.
          </p>}
          {signInError && <p className="login-error" role="alert">{signInError}</p>}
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
