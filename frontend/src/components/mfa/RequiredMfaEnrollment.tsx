import { useEffect, useRef } from 'react'
import { useRequiredMfaEnrollment, REQUIRED_MFA_ERROR_MESSAGES } from '../../hooks/useRequiredMfaEnrollment'
import MfaConfirmForm from './MfaConfirmForm'
import MfaSetupKey from './MfaSetupKey'
import { MFA_MESSAGES } from './mfaMessages'

type Props = {
  onEnrolled: () => void
  onAlreadyEnabled: () => void
  onSessionExpired: () => void
  onRestart: () => void | Promise<void>
  restarting: boolean
  signInError: string
}

export default function RequiredMfaEnrollment({
  onEnrolled,
  onAlreadyEnabled,
  onSessionExpired,
  onRestart,
  restarting,
  signInError
}: Props) {
  const enrollment = useRequiredMfaEnrollment(onEnrolled, onSessionExpired, onAlreadyEnabled)
  const confirming = enrollment.stage.name === 'setup' || enrollment.stage.name === 'pending'
  const heading = useRef<HTMLHeadingElement>(null)

  useEffect(() => {
    heading.current?.focus()
  }, [])

  return <>
    <div role="group" aria-labelledby="mfa-enrollment-required-title">
      <h3 id="mfa-enrollment-required-title" ref={heading} tabIndex={-1}>MFA setup required</h3>
      <p role="status">Set up an authenticator to finish signing in.</p>
    </div>
    {enrollment.stage.name === 'intro' && <button type="button" disabled={enrollment.busy} onClick={() => void enrollment.start()}>
      {enrollment.busy ? 'Starting setup...' : 'Set up authenticator'}
    </button>}
    {enrollment.stage.name === 'setup' && <>
      <MfaSetupKey setup={enrollment.stage.setup} />
    </>}
    {enrollment.stage.name === 'pending' && <p role="status">{MFA_MESSAGES.requiredPending}</p>}
    {confirming && <MfaConfirmForm
      title={enrollment.stage.name === 'setup' ? '2. Confirm the code' : 'Confirm the code'}
      code={enrollment.code}
      onCodeChange={enrollment.setCode}
      busy={enrollment.busy}
      onConfirm={() => void enrollment.confirm()}
    />}
    {enrollment.error && <p className="login-error" role="alert">{REQUIRED_MFA_ERROR_MESSAGES[enrollment.error]}</p>}
    {signInError && <p className="login-error" role="alert">{signInError}</p>}
    <button type="button" className="secondary" disabled={restarting || enrollment.busy} onClick={() => void onRestart()}>
      {restarting ? 'Restarting...' : 'Start sign-in again'}
    </button>
  </>
}
