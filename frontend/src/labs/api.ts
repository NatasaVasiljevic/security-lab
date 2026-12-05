import { apiRequest } from '../api/http'
import type { ApiResult } from '../api/http'
import type {
    LabPreviewResponse,
    SaveEvaluatorKeyRequest,
    StudentLabView,
    StudentTaskView,
} from './types'

export type LabDevUser = 'teacher' | 'student' | 'outsider'

const DEV_USER_IDS: Record<LabDevUser, string> = {
    teacher: '11111111-1111-1111-1111-111111111111',
    student: '22222222-2222-2222-2222-222222222222',
    outsider: '33333333-3333-3333-3333-333333333333',
}

export const LAB_UNAVAILABLE_MESSAGE = 'Laboratorija nije dostupna'

function isRecord(value: unknown): value is Record<string, unknown> {
    return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function isStudentTaskView(value: unknown): value is StudentTaskView {
    return (
        isRecord(value) &&
        typeof value.taskId === 'string' &&
        typeof value.order === 'number' &&
        Number.isFinite(value.order) &&
        typeof value.prompt === 'string' &&
        Array.isArray(value.options) &&
        value.options.every((option: unknown) => typeof option === 'string')
    )
}

function isStudentLabView(value: unknown): value is StudentLabView {
    return (
        isRecord(value) &&
        typeof value.labId === 'string' &&
        typeof value.title === 'string' &&
        typeof value.goal === 'string' &&
        Array.isArray(value.tasks) &&
        value.tasks.every(isStudentTaskView)
    )
}

function isLabPreviewResponse(value: unknown): value is LabPreviewResponse {
    return (
        isRecord(value) &&
        typeof value.isPreview === 'boolean' &&
        (value.state === 'Draft' ||
            value.state === 'Published' ||
            value.state === 'Archived') &&
        isStudentLabView(value.view)
    )
}

// Klijentski model zadržava samo javna polja. Server i dalje mora da vrati odgovor bez tajni.
function copyStudentLabView(view: StudentLabView): StudentLabView {
    return {
        labId: view.labId,
        title: view.title,
        goal: view.goal,
        tasks: view.tasks.map(task => ({
            taskId: task.taskId,
            order: task.order,
            prompt: task.prompt,
            options: [...task.options],
        })),
    }
}

function copyLabPreviewResponse(preview: LabPreviewResponse): LabPreviewResponse {
    return {
        isPreview: preview.isPreview,
        state: preview.state,
        view: copyStudentLabView(preview.view),
    }
}

function validateLabResult<T>(
    result: ApiResult<unknown>,
    isValid: (value: unknown) => value is T,
    copyData: (value: T) => T,
): ApiResult<T> {
    const normalized = normalizeLabResult(result)

    if (!normalized.ok) {
        return normalized
    }

    if (!isValid(normalized.data)) {
        return {
            ok: false,
            error: {
                // Lokalna greška obrade odgovora, nije HTTP status servera.
                status: 0,
                code: 'invalid_response',
                message: 'Server je vratio neočekivan odgovor.',
            },
        }
    }

    return { ok: true, data: copyData(normalized.data) }
}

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
    const result = await apiRequest<unknown>(
        'GET',
        `/api/labs/${encodeURIComponent(labId)}/student-view`,
        undefined,
        getDevHeaders(user),
    )

    return validateLabResult(result, isStudentLabView, copyStudentLabView)
}

export async function getLabPreview(
    labId: string,
    user: LabDevUser,
): Promise<ApiResult<LabPreviewResponse>> {
    const result = await apiRequest<unknown>(
        'GET',
        `/api/labs/${encodeURIComponent(labId)}/preview`,
        undefined,
        getDevHeaders(user),
    )

    return validateLabResult(result, isLabPreviewResponse, copyLabPreviewResponse)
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