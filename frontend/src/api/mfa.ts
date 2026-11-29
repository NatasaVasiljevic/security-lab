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

type RequestFailure =
  | { kind: 'unauthenticated' }
  | { kind: 'csrf' }
  | { kind: 'forbidden' }
  | { kind: 'unavailable' }
  | { kind: 'error' }

export type StartEnrollmentOutcome =
  | { kind: 'ok'; setup: MfaSetup }
  | { kind: 'wrong_password' }
  | { kind: 'already_enabled' }
  | { kind: 'pending' }
  | RequestFailure

export type ConfirmEnrollmentOutcome =
  | { kind: 'enabled' }
  | { kind: 'invalid_code' }
  | RequestFailure

/** Reads the manual key from an `otpauth://totp/...?secret=...` address; null when it is not one. */
export function parseOtpAuthUri(uri: unknown): MfaSetup | null {
  if (typeof uri !== 'string' || !uri.startsWith('otpauth://totp/')) return null
  const query = uri.indexOf('?')
  if (query < 0) return null
  const secret = new URLSearchParams(uri.slice(query + 1)).get('secret')
  return secret && /^[A-Z2-7]+=*$/i.test(secret) ? { uri, secret } : null
}

const postJson = (path: string, data: object, request: AuthRequest) =>
  request(path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(data) })

const readBody = async (res: Response) =>
  (await res.json().catch(() => null)) as { uri?: unknown; code?: unknown } | null

/**
 * Both routes answer a wrong password or code with `401 invalid_mfa`, so a 401 does not always end the session.
 * `/api/auth/me` decides: 200 means the input was refused, 401 means the session is gone (`sessionRequest`
 * then signs the user out), and any other answer says nothing about either.
 */
async function afterUnauthorized<Refused>(refused: Refused, sessionRequest: AuthRequest) {
  const me = await sessionRequest('/api/auth/me').catch(() => null)
  if (me?.status === 200) return refused
  return { kind: me?.status === 401 ? 'unauthenticated' : 'error' } as const
}

function failure(status: number, code: unknown): RequestFailure {
  if (status === 403) return { kind: code === 'csrf_invalid' ? 'csrf' : 'forbidden' }
  if (status === 503) return { kind: 'unavailable' }
  return { kind: 'error' }
}

/**
 * `password` is the step-up check of #252. `sessionRequest` is `useAuth().request`; the POST goes through
 * `plainRequest`, which has no global 401 handler.
 */
export async function startMfaEnrollment(
  password: string,
  sessionRequest: AuthRequest = apiFetch,
  plainRequest: AuthRequest = apiFetch,
): Promise<StartEnrollmentOutcome> {
  let res: Response
  try {
    res = await postJson('/api/auth/mfa/enroll', { password }, plainRequest)
  } catch {
    return { kind: 'error' }
  }

  const body = await readBody(res)

  switch (res.status) {
    case 200: {
      const setup = parseOtpAuthUri(body?.uri)
      return setup ? { kind: 'ok', setup } : { kind: 'error' }
    }
    case 401:
      return afterUnauthorized({ kind: 'wrong_password' } as const, sessionRequest)
    case 409:
      if (body?.code === 'mfa_already_enabled') return { kind: 'already_enabled' }
      if (body?.code === 'mfa_enrollment_pending') return { kind: 'pending' }
      return { kind: 'error' }
    default:
      return failure(res.status, body?.code)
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
    res = await postJson('/api/auth/mfa/enroll/confirm', { code }, plainRequest)
  } catch {
    return { kind: 'error' }
  }

  switch (res.status) {
    case 200:
      return { kind: 'enabled' }
    case 400:
      return { kind: 'invalid_code' }
    case 401: {
      return afterUnauthorized({ kind: 'invalid_code' } as const, sessionRequest)
    }
    default:
      return failure(res.status, (await readBody(res))?.code)
  }
}
