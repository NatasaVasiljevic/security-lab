import { apiRequest } from '../api/http'
import type { ApiResult } from '../api/http'
import type {
    LabPreviewResponse,
    SaveEvaluatorKeyRequest,
    StudentLabView,
} from './types'

export type LabDevUser = 'teacher' | 'student' | 'outsider'

const DEV_USER_IDS: Record<LabDevUser, string> = {
    teacher: '11111111-1111-1111-1111-111111111111',
    student: '22222222-2222-2222-2222-222222222222',
    outsider: '33333333-3333-3333-3333-333333333333',
}

export const LAB_UNAVAILABLE_MESSAGE = 'Laboratorija nije dostupna'

function getDevHeaders(user: LabDevUser): Record<string, string> {
    if (import.meta.env.DEV && import.meta.env.MODE === 'mock') {
        return { 'X-Stub-User': DEV_USER_IDS[user] }
    }

    return {}
}

function normalizeLabResult<T>(result: ApiResult<T>): ApiResult<T> {
    if (result.ok) {
        return result
    }

    const status = result.error.status

    if (status === 401) {
        return {
            ok: false,
            error: {
                status: 401,
                code: 'unauthenticated',
                message: 'Prijavite se da biste nastavili.',
            },
        }
    }

    if (status === 403 || status === 404) {
        return {
            ok: false,
            error: {
                status: 404,
                code: 'lab_unavailable',
                message: LAB_UNAVAILABLE_MESSAGE,
            },
        }
    }

    return result
}

export async function getStudentLab(
    labId: string,
    user: LabDevUser,
): Promise<ApiResult<StudentLabView>> {
    const result = await apiRequest<StudentLabView>(
        'GET',
        `/api/labs/${encodeURIComponent(labId)}/student-view`,
        undefined,
        getDevHeaders(user),
    )

    return normalizeLabResult(result)
}

export async function getLabPreview(
    labId: string,
    user: LabDevUser,
): Promise<ApiResult<LabPreviewResponse>> {
    const result = await apiRequest<LabPreviewResponse>(
        'GET',
        `/api/labs/${encodeURIComponent(labId)}/preview`,
        undefined,
        getDevHeaders(user),
    )

    return normalizeLabResult(result)
}

export async function saveEvaluatorKey(
    labId: string,
    request: SaveEvaluatorKeyRequest,
    user: LabDevUser,
): Promise<ApiResult<void>> {
    const result = await apiRequest<void>(
        'PUT',
        `/api/labs/${encodeURIComponent(labId)}/evaluator-key`,
        request,
        getDevHeaders(user),
    )

    if (result.ok) {
        return { ok: true, data: undefined }
    }

    const status = result.error.status

    if (status === 401 || status === 403 || status === 404) {
        return normalizeLabResult(result)
    }

    if (status === 400) {
        return {
            ok: false,
            error: {
                status: 400,
                code: 'key_invalid',
                message:
                    'Ključ nije ispravan. Unesite po jedan neprazan odgovor za svaki zadatak, najviše 4096 karaktera.',
            },
        }
    }

    if (status === 409) {
        return {
            ok: false,
            error: {
                status: 409,
                code: 'lab_published',
                message:
                    'Laboratorija je objavljena ili arhivirana. Ključ se više ne može menjati.',
            },
        }
    }

    return {
        ok: false,
        error: {
            status,
            code: 'key_save_failed',
            message: 'Ključ nije sačuvan. Pokušajte ponovo kasnije.',
        },
    }
}