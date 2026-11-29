import { apiFetch } from '../auth/apiClient'
import type { AuthRequest } from './sessions'

// IDN-06 / US-20: TOTP enrollment of the signed-in account (backend: US-17).
// The outcomes carry no server text, so a message on screen can never repeat a secret, a token or an internal detail.

export type MfaSetup = {
  /** The otpauth:// address, turned into a QR code in the browser. It contains the secret. */
  uri: string
  /** The Base32 key for manual entry. */
  secret: string
}

export type StartEnrollmentOutcome =
  | { kind: 'ok'; setup: MfaSetup }
  | { kind: 'already_enabled' }
  | { kind: 'pending' }
  | { kind: 'unauthenticated' }
  | { kind: 'forbidden' }
  | { kind: 'unavailable' }
  | { kind: 'error' }

export type ConfirmEnrollmentOutcome =
  | { kind: 'enabled' }
  | { kind: 'invalid_code' }
  | { kind: 'unauthenticated' }
  | { kind: 'forbidden' }
  | { kind: 'unavailable' }
  | { kind: 'error' }

/** Reads the manual key from an `otpauth://totp/...?secret=...` address; null when it is not one. */
export function parseOtpAuthUri(uri: unknown): MfaSetup | null {
  if (typeof uri !== 'string' || !uri.startsWith('otpauth://totp/')) return null
  const query = uri.indexOf('?')
  if (query < 0) return null
  const secret = new URLSearchParams(uri.slice(query + 1)).get('secret')
  return secret && /^[A-Z2-7]+=*$/i.test(secret) ? { uri, secret } : null
}

/** `request` is `useAuth().request`: any 401 here means the session is no longer valid. */
export async function startMfaEnrollment(request: AuthRequest = apiFetch): Promise<StartEnrollmentOutcome> {
  let res: Response
  try {
    res = await request('/api/auth/mfa/enroll', { method: 'POST' })
  } catch {
    return { kind: 'error' }
  }

  const body = (await res.json().catch(() => null)) as { uri?: unknown; code?: unknown } | null

  switch (res.status) {
    case 200: {
      const setup = parseOtpAuthUri(body?.uri)
      return setup ? { kind: 'ok', setup } : { kind: 'error' }
    }
    case 401:
      return { kind: 'unauthenticated' }
    case 403:
      return { kind: 'forbidden' }
    case 409:
      if (body?.code === 'mfa_already_enabled') return { kind: 'already_enabled' }
      if (body?.code === 'mfa_enrollment_pending') return { kind: 'pending' }
      return { kind: 'error' }
    case 503:
      return { kind: 'unavailable' }
    default:
      return { kind: 'error' }
  }
}

/**
 * The server answers a wrong code with `401 invalid_mfa`, so a 401 here does not always end the session.
 * The confirmation therefore goes through `plainRequest`, which has no global 401 handler, and `/api/auth/me`
 * (sent through `sessionRequest`) decides: if the session is gone, that call signs the user out.
 */
export async function confirmMfaEnrollment(
  code: string,
  sessionRequest: AuthRequest = apiFetch,
  plainRequest: AuthRequest = apiFetch,
): Promise<ConfirmEnrollmentOutcome> {
  let res: Response
  try {
    res = await plainRequest('/api/auth/mfa/enroll/confirm', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ code }),
    })
  } catch {
    return { kind: 'error' }
  }

  switch (res.status) {
    case 200:
      return { kind: 'enabled' }
    case 400:
      return { kind: 'invalid_code' }
    case 401: {
      const me = await sessionRequest('/api/auth/me').catch(() => null)
      if (me === null) return { kind: 'error' }
      return me.status === 401 ? { kind: 'unauthenticated' } : { kind: 'invalid_code' }
    }
    case 403:
      return { kind: 'forbidden' }
    case 503:
      return { kind: 'unavailable' }
    default:
      return { kind: 'error' }
  }
}
