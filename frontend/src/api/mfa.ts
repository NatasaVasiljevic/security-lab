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

type NonSessionRequestFailure = Exclude<RequestFailure, { kind: 'unauthenticated' }>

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

export type StartRequiredEnrollmentOutcome =
  | { kind: 'ok'; setup: MfaSetup }
  | { kind: 'already_enabled' }
  | { kind: 'pending' }
  | { kind: 'session_expired' }
  | NonSessionRequestFailure

export type ConfirmRequiredEnrollmentOutcome =
  | { kind: 'enabled' }
  | { kind: 'invalid_code' }
  | { kind: 'session_expired' }
  | NonSessionRequestFailure

/** Reads the manual key from an `otpauth://totp/...?secret=...` address; any other value is an error. */
function readSetup(uri?: string): { kind: 'ok'; setup: MfaSetup } | { kind: 'error' } {
  if (typeof uri !== 'string' || !uri.startsWith('otpauth://totp/') || !uri.includes('?')) return { kind: 'error' }
  const secret = new URLSearchParams(uri.slice(uri.indexOf('?') + 1)).get('secret') ?? ''
  return /^[A-Z2-7]+=*$/i.test(secret) ? { kind: 'ok', setup: { uri, secret } } : { kind: 'error' }
}

type ResponseBody = { uri?: string; code?: string }

/** A request that gets no answer becomes `Response.error()` (status 0), so the callers handle only statuses. */
const send = (request: AuthRequest, path: string, init?: RequestInit) =>
  request(path, init).then(res => res, () => Response.error())

const postJson = (path: string, data: object, request: AuthRequest) =>
  send(request, path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(data) })

/** A body that is missing or is not JSON reads as an empty object. */
const readBody = (res: Response) =>
  res.json().then((body: ResponseBody) => Object(body) as ResponseBody, () => ({}) as ResponseBody)

/**
 * Both routes answer a wrong password or code with `401 invalid_mfa`, so a 401 does not always end the session.
 * `/api/auth/me` decides: 200 means the input was refused, 401 means the session is gone (`sessionRequest`
 * then signs the user out), and any other answer says nothing about either.
 */
async function afterUnauthorized<Refused>(refused: Refused, sessionRequest: AuthRequest) {
  const { status } = await send(sessionRequest, '/api/auth/me')
  if (status === 200) return refused
  return { kind: status === 401 ? 'unauthenticated' : 'error' } as const
}

function failure(status: number, code?: string): NonSessionRequestFailure {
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
  const res = await postJson('/api/auth/mfa/enroll', { password }, plainRequest)
  const body = await readBody(res)

  switch (res.status) {
    case 200:
      return readSetup(body.uri)
    case 401:
      return afterUnauthorized({ kind: 'wrong_password' } as const, sessionRequest)
    case 409:
      if (body.code === 'mfa_already_enabled') return { kind: 'already_enabled' }
      if (body.code === 'mfa_enrollment_pending') return { kind: 'pending' }
      return { kind: 'error' }
    default:
      return failure(res.status, body.code)
  }
}

/** Required enrollment runs inside the MfaPending session created by login. */
export async function startRequiredMfaEnrollment(
  request: AuthRequest = apiFetch,
): Promise<StartRequiredEnrollmentOutcome> {
  const res = await send(request, '/api/auth/mfa/enroll/required', { method: 'POST' })
  const body = await readBody(res)

  switch (res.status) {
    case 200:
      return readSetup(body.uri)
    case 401:
      return body.code === 'session_invalid' ? { kind: 'session_expired' } : { kind: 'forbidden' }
    case 409:
      if (body.code === 'mfa_already_enabled') return { kind: 'already_enabled' }
      if (body.code === 'mfa_enrollment_pending') return { kind: 'pending' }
      return { kind: 'error' }
    default:
      return failure(res.status, body.code)
  }
}

/** Unlike active-session enrollment, a required-enrollment 401 must not be checked via /api/auth/me. */
export async function confirmRequiredMfaEnrollment(
  code: string,
  request: AuthRequest = apiFetch,
): Promise<ConfirmRequiredEnrollmentOutcome> {
  const res = await postJson('/api/auth/mfa/enroll/required/confirm', { code }, request)

  switch (res.status) {
    case 200:
      return { kind: 'enabled' }
    case 400:
      return { kind: 'invalid_code' }
    case 401: {
      const body = await readBody(res)
      return body.code === 'session_invalid' ? { kind: 'session_expired' } : { kind: 'invalid_code' }
    }
    default:
      return failure(res.status, (await readBody(res)).code)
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
  const res = await postJson('/api/auth/mfa/enroll/confirm', { code }, plainRequest)

  switch (res.status) {
    case 200:
      return { kind: 'enabled' }
    case 400:
      return { kind: 'invalid_code' }
    case 401:
      return afterUnauthorized({ kind: 'invalid_code' } as const, sessionRequest)
    default:
      return failure(res.status, (await readBody(res)).code)
  }
}
