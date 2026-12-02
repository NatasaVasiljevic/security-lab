import { useRequiredMfaEnrollment, REQUIRED_MFA_ERROR_MESSAGES } from '../hooks/useRequiredMfaEnrollment'
import LoginForm from '../components/LoginForm'
import MfaVerificationForm from '../components/MfaVerificationForm'
import MfaConfirmForm from '../components/mfa/MfaConfirmForm'
import MfaSetupKey from '../components/mfa/MfaSetupKey'
import { MFA_MESSAGES } from '../components/mfa/mfaMessages'
import { OidcFailureNotice, OidcLoginButton } from '../components/OidcLogin'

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
  signInError,
  onLoginAttempt,
  onMfaAttempt,
  onSessionExpired,
  verifying,
  onVerifyingChange,
  mfaError,
  onMfaErrorChange
}: Props) {
  const enrollment = useRequiredMfaEnrollment(
    () => onMfaRequired(true),
    onSessionExpired,
    () => onMfaRequired(),
  )

  return <section className="login-page">
    <h2>Log in</h2>
    {mfaEnrollmentRequired
      ? <>
          <div role="group" aria-labelledby="mfa-enrollment-required-title">
            <h3 id="mfa-enrollment-required-title">MFA setup required</h3>
            <p role="status">Set up an authenticator to finish signing in.</p>
          </div>
          {enrollment.stage.name === 'intro' && <button type="button" disabled={enrollment.busy} onClick={() => void enrollment.start()}>
            {enrollment.busy ? 'Starting setup…' : 'Set up authenticator'}
          </button>}
          {enrollment.stage.name === 'setup' && <>
            <MfaSetupKey setup={enrollment.stage.setup} />
            <MfaConfirmForm
              title="2. Confirm the code"
              code={enrollment.code}
              onCodeChange={enrollment.setCode}
              busy={enrollment.busy}
              onConfirm={() => void enrollment.confirm()}
            />
          </>}
          {enrollment.stage.name === 'pending' && <p role="status">{MFA_MESSAGES.requiredPending}</p>}
          {enrollment.error && <p className="login-error" role="alert">{REQUIRED_MFA_ERROR_MESSAGES[enrollment.error]}</p>}
          {signInError && <p className="login-error" role="alert">{signInError}</p>}
          <button type="button" className="secondary" disabled={restarting || enrollment.busy} onClick={() => {
            enrollment.reset()
            void onRestart()
          }}>
            {restarting ? 'Restarting…' : 'Start sign-in again'}
          </button>
        </>
      : mfaPending
      ? <>
          <div aria-labelledby="mfa-pending-title">
            <h3 id="mfa-pending-title">Additional verification required</h3>
            <p role="status">Enter the code from your authenticator app to finish signing in.</p>
            {mfaEnrolled && <p role="status">{MFA_MESSAGES.verificationAfterEnrollment}</p>}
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
