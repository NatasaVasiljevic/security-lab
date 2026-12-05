import { useCallback, useEffect, useRef } from 'react'
import { useLocation, useSearchParams } from 'react-router-dom'

/**
 * IDN-06 / IDN-08 (#435): after an OIDC login that created a `MfaPending` session, the backend redirects to
 * `/login?mfa=enroll` (the role requires MFA and the account has none) or `/login?mfa=verify` (enter the code).
 */
export const OIDC_MFA_PARAM = 'mfa'

export type OidcMfaStep = 'enroll' | 'verify'

/** Enrollment wins when both values are present, as in `LoginForm`. Any other value means no MFA step. */
export function readOidcMfaStep(params: URLSearchParams): OidcMfaStep | null {
  const values = params.getAll(OIDC_MFA_PARAM)
  if (values.includes('enroll')) return 'enroll'
  if (values.includes('verify')) return 'verify'
  return null
}

type Handlers = {
  /** True while the login page already shows an MFA step; the URL then does not restart it. */
  inMfaStep: boolean
  onEnroll: () => void
  onVerify: () => void
}

/**
 * The URL only picks the screen. It is never rendered and proves nothing: the MFA endpoints accept only a
 * `MfaPending` session and answer anything else with `401 session_invalid`, which ends in `onSessionExpired`.
 * `clear()` removes `?mfa=` without a new history entry, so a refresh or Back does not reopen the step.
 */
export function useOidcMfaRedirect({ inMfaStep, onEnroll, onVerify }: Handlers) {
  const [params, setParams] = useSearchParams()
  const routerState: unknown = useLocation().state
  const step = readOidcMfaStep(params)
  const latest = useRef({ inMfaStep, onEnroll, onVerify })

  useEffect(() => {
    latest.current = { inMfaStep, onEnroll, onVerify }
  })

  // Runs only when the step in the URL changes, so the parent's new callbacks on every render do not re-enter it.
  useEffect(() => {
    const handlers = latest.current
    if (step === null || handlers.inMfaStep) return
    if (step === 'enroll') handlers.onEnroll()
    else handlers.onVerify()
  }, [step])

  // Keeps the other parameters and the router state (`from`, the path to return to after sign-in).
  const clear = useCallback(() => {
    if (!params.has(OIDC_MFA_PARAM)) return
    const next = new URLSearchParams(params)
    next.delete(OIDC_MFA_PARAM)
    setParams(next, { replace: true, state: routerState })
  }, [params, routerState, setParams])

  return { clear }
}
