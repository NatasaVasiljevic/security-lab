import { describe, expect, it, vi } from 'vitest'
import type { AuthRequest } from './sessions'
import { confirmRequiredMfaEnrollment, startRequiredMfaEnrollment } from './mfa'

const START = '/api/auth/mfa/enroll/required'
const CONFIRM = '/api/auth/mfa/enroll/required/confirm'
const URI = 'otpauth://totp/Security%20Lab:a%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=Security%20Lab'
const json = (status: number, body: object = {}) => new Response(JSON.stringify(body), { status })

function requestWith(response: Response | Error): AuthRequest {
  return vi.fn(async (_input: RequestInfo | URL, _init?: RequestInit) => {
    if (response instanceof Error) throw response
    return response
  })
}

describe('required MFA enrollment API', () => {
  it('starts enrollment without sending a password and reads the setup key', async () => {
    const request = requestWith(json(200, { uri: URI }))

    const result = await startRequiredMfaEnrollment(request)

    expect(result).toEqual({ kind: 'ok', setup: { uri: URI, secret: 'JBSWY3DPEHPK3PXP' } })
    expect(request).toHaveBeenCalledWith(START, { method: 'POST' })
  })

  it.each([
    ['mfa_already_enabled', 'already_enabled'],
    ['mfa_enrollment_pending', 'pending'],
  ] as const)('maps a 409 %s response', async (code, kind) => {
    expect(await startRequiredMfaEnrollment(requestWith(json(409, { code })))).toEqual({ kind })
  })

  it('maps only session_invalid to session_expired during enrollment', async () => {
    expect(await startRequiredMfaEnrollment(requestWith(json(401, { code: 'session_invalid' })))).toEqual({ kind: 'session_expired' })
    expect(await startRequiredMfaEnrollment(requestWith(json(401, { code: 'invalid_mfa' })))).toEqual({ kind: 'forbidden' })
    expect(await startRequiredMfaEnrollment(requestWith(json(401)))).toEqual({ kind: 'forbidden' })
  })

  it('confirms with the code and maps success', async () => {
    const request = requestWith(json(200))

    expect(await confirmRequiredMfaEnrollment('123456', request)).toEqual({ kind: 'enabled' })
    expect(request).toHaveBeenCalledWith(CONFIRM, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ code: '123456' }),
    })
  })

  it('distinguishes an expired session from a rejected code without another request', async () => {
    const expiredRequest = requestWith(json(401, { code: 'session_invalid' }))
    const invalidRequest = requestWith(json(401, { code: 'invalid_mfa' }))

    expect(await confirmRequiredMfaEnrollment('123456', expiredRequest)).toEqual({ kind: 'session_expired' })
    expect(await confirmRequiredMfaEnrollment('123456', invalidRequest)).toEqual({ kind: 'invalid_code' })
    expect(expiredRequest).toHaveBeenCalledTimes(1)
    expect(invalidRequest).toHaveBeenCalledTimes(1)
  })

  it('maps a 400 response to invalid_code', async () => {
    expect(await confirmRequiredMfaEnrollment('123456', requestWith(json(400)))).toEqual({ kind: 'invalid_code' })
  })

  it.each([
    [403, 'csrf_invalid', 'csrf'],
    [503, 'mfa_unavailable', 'unavailable'],
  ] as const)('maps an enrollment failure %i %s', async (status, code, kind) => {
    expect(await startRequiredMfaEnrollment(requestWith(json(status, { code })))).toEqual({ kind })
    expect(await confirmRequiredMfaEnrollment('123456', requestWith(json(status, { code })))).toEqual({ kind })
  })

  it('maps a network failure to a generic error', async () => {
    expect(await startRequiredMfaEnrollment(requestWith(new Error('offline')))).toEqual({ kind: 'error' })
    expect(await confirmRequiredMfaEnrollment('123456', requestWith(new Error('offline')))).toEqual({ kind: 'error' })
  })
})
