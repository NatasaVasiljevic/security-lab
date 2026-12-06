import { describe, expect, it, vi } from 'vitest'
import {
    BACKUP_CODE_ENDPOINTS,
    generateBackupCodes,
    verifyBackupCode,
    isValidBackupCode,
} from './backupCodes'

const CODE = '01234567-89ABCDEF-01234567-89ABCDEF'

const CODES = Array.from({ length: 10 }, (_, index) =>
    `${index.toString(16).toUpperCase().padStart(8, '0')}-89ABCDEF-01234567-89ABCDEF`,
)

const json = (status: number, body: object = {}) =>
    new Response(JSON.stringify(body), { status })

describe('Backup code generation API', () => {
    it('returns the complete unique set of valid codes', async () => {
        const request = vi.fn(async () => json(200, { codes: CODES }))

        const result = await generateBackupCodes(
            'TestPassword123!',
            request,
            request,
        )

        expect(result).toEqual({ kind: 'generated', codes: CODES })

        expect(request).toHaveBeenCalledWith(
            BACKUP_CODE_ENDPOINTS.generate,
            expect.objectContaining({
                method: 'POST',
                cache: 'no-store',
                body: JSON.stringify({
                    currentPassword: 'TestPassword123!',
                }),
            }),
        )
    })

    it.each([
        {},
        { codes: [] },
        { codes: [CODE] },
        { codes: Array(10).fill(CODE) },
        { codes: Array(10).fill('invalid') },
        { codes: 'invalid' },
        { codes: Array(10).fill(123) },
    ])('rejects malformed response bodies', async body => {
        const request = vi.fn(async () => json(200, body))

        expect(await generateBackupCodes(
            'TestPassword123!',
            request,
            request,
        )).toEqual({ kind: 'error' })
    })

    it.each(['', '   ', 'A'.repeat(129)])(
        'rejects an invalid password before sending a request',
        async password => {
            const request = vi.fn(async () => json(200))

            expect(await generateBackupCodes(
                password,
                request,
                request,
            )).toEqual({ kind: 'rejected' })

            expect(request).not.toHaveBeenCalled()
        },
    )

    it.each([
        [200, 'rejected'],
        [401, 'unauthenticated'],
        [503, 'error'],
    ] as const)('handles a generation 401 with session status %i',
        async (status, kind) => {
            const generationRequest = vi.fn(async () => json(401))
            const sessionRequest = vi.fn(async () => json(status))

            expect(await generateBackupCodes(
                'TestPassword123!',
                sessionRequest,
                generationRequest,
            )).toEqual({ kind })

            expect(sessionRequest).toHaveBeenCalledOnce()
        },
    )

    it.each([
        [403, 'csrf_invalid', 'csrf'],
        [403, 'access_denied', 'forbidden'],
        [429, 'rate_limited', 'rate_limited'],
        [503, 'unavailable', 'unavailable'],
    ] as const)('maps failure status %i', async (status, code, kind) => {
        const request = vi.fn(async () => json(status, { code }))

        expect(await generateBackupCodes(
            'TestPassword123!',
            request,
            request,
        )).toEqual({ kind })
    })

    it('does not expose network error details', async () => {
        const request = vi.fn(async () =>
            Promise.reject(new Error('Internal details')))

        expect(await generateBackupCodes(
            'TestPassword123!',
            request,
            request,
        )).toEqual({ kind: 'error' })
    })
})

describe('Backup code verification API', () => {
    it('normalizes a valid code and verifies it', async () => {
        const request = vi.fn(async () => json(200))

        expect(await verifyBackupCode(
            CODE.toLowerCase(),
            request,
        )).toEqual({ kind: 'verified' })

        expect(request).toHaveBeenCalledWith(
            BACKUP_CODE_ENDPOINTS.verify,
            expect.objectContaining({
                method: 'POST',
                cache: 'no-store',
                body: JSON.stringify({ code: CODE }),
            }),
        )
    })

    it.each([
        '',
        '123456',
        'invalid-code',
        CODE.replace('A', 'G'),
    ])('rejects malformed codes before sending a request', async code => {
        const request = vi.fn(async () => json(200))

        expect(isValidBackupCode(code)).toBe(false)

        expect(await verifyBackupCode(
            code,
            request,
        )).toEqual({ kind: 'invalid_code' })

        expect(request).not.toHaveBeenCalled()
    })

    it.each([
        [401, 'session_invalid', 'session_expired'],
        [401, 'invalid_mfa', 'invalid_code'],
        [400, 'invalid_request', 'invalid_code'],
        [403, 'csrf_invalid', 'csrf'],
        [403, 'access_denied', 'forbidden'],
        [429, 'rate_limited', 'rate_limited'],
        [503, 'unavailable', 'unavailable'],
    ] as const)('maps verification failure %i %s',
        async (status, code, kind) => {
            const request = vi.fn(async () => json(status, { code }))

            expect(await verifyBackupCode(
                CODE,
                request,
            )).toEqual({ kind })

            expect(request).toHaveBeenCalledOnce()
        },
    )
})