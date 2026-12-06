import { apiFetch } from '../auth/apiClient'
import type { AuthRequest } from './sessions'

export const BACKUP_CODE_COUNT = 10
export const BACKUP_CODE_LENGTH = 35

export const BACKUP_CODE_ENDPOINTS = {
    generate: '/api/auth/mfa/backup-codes/generate',
    verify: '/api/auth/mfa/backup-codes/verify',
} as const

type RequestFailure =
    | { kind: 'csrf' }
    | { kind: 'forbidden' }
    | { kind: 'rate_limited' }
    | { kind: 'unavailable' }
    | { kind: 'error' }

export type BackupCodeGenerationOutcome =
    | { kind: 'generated'; codes: readonly string[] }
    | { kind: 'rejected' }
    | { kind: 'unauthenticated' }
    | RequestFailure

export type BackupCodeVerificationOutcome =
    | { kind: 'verified' }
    | { kind: 'invalid_code' }
    | { kind: 'session_expired' }
    | RequestFailure

type ResponseBody = {
    codes?: string[]
    code?: string
}

export function normalizeBackupCode(code: string): string {
    return code.trim().toUpperCase()
}

export function isValidBackupCode(code: string): boolean {
    return /^[0-9A-F]{8}(?:-[0-9A-F]{8}){3}$/.test(code)
}

async function readBody(response: Response): Promise<ResponseBody> {
    try {
        const body: ResponseBody = await response.json()

        return body && typeof body === 'object' && !Array.isArray(body)
            ? body
            : {}
    } catch {
        return {}
    }
}

function failure(status: number, code?: string): RequestFailure {
    if (status === 403) {
        return { kind: code === 'csrf_invalid' ? 'csrf' : 'forbidden' }
    }

    if (status === 429) return { kind: 'rate_limited' }
    if (status >= 500) return { kind: 'unavailable' }

    return { kind: 'error' }
}

async function send(
    request: AuthRequest,
    path: string,
    data: object,
    signal?: AbortSignal,
): Promise<Response> {
    try {
        return await request(path, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(data),
            cache: 'no-store',
            signal,
        })
    } catch {
        return Response.error()
    }
}

export async function generateBackupCodes(
    currentPassword: string,
    sessionRequest: AuthRequest = apiFetch,
    plainRequest: AuthRequest = apiFetch,
    signal?: AbortSignal,
): Promise<BackupCodeGenerationOutcome> {
    if (!currentPassword.trim() || currentPassword.length > 128) {
        return { kind: 'rejected' }
    }

    const response = await send(
        plainRequest,
        BACKUP_CODE_ENDPOINTS.generate,
        { currentPassword },
        signal,
    )

    if (response.status === 200) {
        const body = await readBody(response)
        const codes = body.codes

        if (
            !Array.isArray(codes) ||
            codes.length !== BACKUP_CODE_COUNT ||
            !codes.every(code =>
                typeof code === 'string' && isValidBackupCode(code)) ||
            new Set(codes).size !== BACKUP_CODE_COUNT
        ) {
            return { kind: 'error' }
        }

        return { kind: 'generated', codes: [...codes] }
    }

    if (response.status === 401) {
        try {
            const session = await sessionRequest('/api/auth/me', {
                cache: 'no-store',
                signal,
            })

            if (session.status === 200) return { kind: 'rejected' }
            if (session.status === 401) return { kind: 'unauthenticated' }

            return { kind: 'error' }
        } catch {
            return { kind: 'error' }
        }
    }

    if (response.status === 400) return { kind: 'rejected' }

    return failure(response.status, (await readBody(response)).code)
}

export async function verifyBackupCode(
    value: string,
    request: AuthRequest = apiFetch,
    signal?: AbortSignal,
): Promise<BackupCodeVerificationOutcome> {
    const code = normalizeBackupCode(value)

    if (!isValidBackupCode(code)) return { kind: 'invalid_code' }

    const response = await send(
        request,
        BACKUP_CODE_ENDPOINTS.verify,
        { code },
        signal,
    )

    if (response.status === 200) return { kind: 'verified' }

    const body = await readBody(response)

    if (response.status === 401) {
        return {
            kind: body.code === 'session_invalid'
                ? 'session_expired'
                : 'invalid_code',
        }
    }

    if (response.status === 400) return { kind: 'invalid_code' }

    return failure(response.status, body.code)
}