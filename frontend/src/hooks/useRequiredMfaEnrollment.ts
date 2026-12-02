import { useRef, useState } from 'react'
import { confirmRequiredMfaEnrollment, startRequiredMfaEnrollment } from '../api/mfa'
import type { MfaSetup } from '../api/mfa'
import { MFA_MESSAGES } from '../components/mfa/mfaMessages'
import { TOTP_CODE_LENGTH } from '../components/mfa/TotpCodeField'

export type RequiredMfaStage =
  | { name: 'intro' }
  | { name: 'setup'; setup: MfaSetup }
  | { name: 'pending' }
  | { name: 'enabled' }
  | { name: 'already_enabled' }

export type RequiredMfaErrorKind =
  | 'incomplete'
  | 'invalidCode'
  | 'csrf'
  | 'forbidden'
  | 'unavailable'
  | 'error'

export function useRequiredMfaEnrollment(
  onEnrolled: () => void,
  onSessionExpired: () => void,
  onAlreadyEnabled: () => void = onEnrolled,
) {
  const [stage, setStage] = useState<RequiredMfaStage>({ name: 'intro' })
  const [code, setCode] = useState('')
  const [error, setError] = useState<RequiredMfaErrorKind>()
  const [busy, setBusy] = useState(false)
  const inFlight = useRef(false)

  const expireSession = () => {
    setCode('')
    setStage({ name: 'intro' })
    onSessionExpired()
  }

  async function run(action: () => Promise<void>) {
    if (inFlight.current) return

    inFlight.current = true
    setBusy(true)
    setError(undefined)
    try {
      await action()
    } finally {
      inFlight.current = false
      setBusy(false)
    }
  }

  const start = () => run(async () => {
    const outcome = await startRequiredMfaEnrollment()
    switch (outcome.kind) {
      case 'ok':
        setCode('')
        setStage({ name: 'setup', setup: outcome.setup })
        break
      case 'already_enabled':
        setStage({ name: 'already_enabled' })
        onAlreadyEnabled()
        break
      case 'pending':
        setStage({ name: 'pending' })
        break
      case 'session_expired':
      case 'unauthenticated':
        expireSession()
        break
      default:
        setError(outcome.kind)
    }
  })

  const confirm = () => {
    if (code.length !== TOTP_CODE_LENGTH) {
      setError('incomplete')
      return
    }

    return run(async () => {
      const outcome = await confirmRequiredMfaEnrollment(code)
      switch (outcome.kind) {
        case 'enabled':
          setCode('')
          setStage({ name: 'enabled' })
          onEnrolled()
          break
        case 'invalid_code':
          setCode('')
          setError('invalidCode')
          break
        case 'session_expired':
        case 'unauthenticated':
          expireSession()
          break
        default:
          setError(outcome.kind)
      }
    })
  }

  const updateCode = (value: string) => {
    setCode(value)
    setError(undefined)
  }

  const reset = () => {
    setCode('')
    setStage({ name: 'intro' })
    setError(undefined)
  }

  return { stage, code, setCode: updateCode, error, busy, start, confirm, reset }
}

export const REQUIRED_MFA_ERROR_MESSAGES: Record<RequiredMfaErrorKind, string> = {
  incomplete: MFA_MESSAGES.incomplete,
  invalidCode: MFA_MESSAGES.requiredInvalidCode,
  csrf: MFA_MESSAGES.csrf,
  forbidden: MFA_MESSAGES.forbidden,
  unavailable: MFA_MESSAGES.unavailable,
  error: MFA_MESSAGES.error,
}
