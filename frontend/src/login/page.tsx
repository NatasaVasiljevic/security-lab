import { useEffect, useRef } from 'react'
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
  onRestart,
  restarting,
  signInError,
  onLoginAttempt,
  onMfaAttempt,
  onSessionExpired,
  verifying,
  onVerifyingChange,
  mfaError,
  onMfaErrorChange
}: Props) {
  const enrollmentHeading = useRef<HTMLHeadingElement>(null)

  useEffect(() => {
    if (mfaEnrollmentRequired) enrollmentHeading.current?.focus()
  }, [mfaEnrollmentRequired])

  return <section className="login-page">
    <h2>Log in</h2>
    {mfaEnrollmentRequired
      ? <>
          <div role="group" aria-labelledby="mfa-enrollment-required-title">
            <h3 id="mfa-enrollment-required-title" ref={enrollmentHeading} tabIndex={-1}>MFA setup required</h3>
            <p role="status">Your account must be enrolled in an authenticator before you can sign in. MFA enrollment through this screen is not available yet.</p>
          </div>
          {signInError && <p className="login-error" role="alert">{signInError}</p>}
          <button type="button" className="secondary" disabled={restarting} onClick={onRestart}>
            {restarting ? 'Restarting…' : 'Start sign-in again'}
          </button>
        </>
      : mfaPending
      ? <>
          <div role="group" aria-labelledby="mfa-pending-title">
            <h3 id="mfa-pending-title">Additional verification required</h3>
            <p role="status">Enter the code from your authenticator app to finish signing in.</p>
          </div>
          <MfaVerificationForm
            onSuccess={onMfaSuccess}
            onAttempt={onMfaAttempt}
            onSessionExpired={onSessionExpired}
            onVerifyingChange={onVerifyingChange}
            error={mfaError}
            onErrorChange={onMfaErrorChange}
            verifying={verifying}
          />
          {signInError && <p className="login-error" role="alert">{signInError}</p>}
          <button type="button" className="secondary" disabled={restarting || verifying} onClick={onRestart}>
            {restarting ? 'Restarting…' : 'Start sign-in again'}
          </button>
        </>
      : <>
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
