import type { LabState, StudentLabView } from './types'

export const PUBLISHED_LAB_ID =
    '44444444-4444-4444-4444-444444444444'

export const DRAFT_LAB_ID =
    '55555555-5555-5555-5555-555555555555'

const TEACHER_ID = '11111111-1111-1111-1111-111111111111'
const STUDENT_ID = '22222222-2222-2222-2222-222222222222'

const states = new Map<string, LabState>([
    [PUBLISHED_LAB_ID, 'Published'],
    [DRAFT_LAB_ID, 'Draft'],
])

const labsWithCompleteKey = new Set<string>([
    PUBLISHED_LAB_ID,
])

function isMockMode(): boolean {
    return import.meta.env.DEV &&
        import.meta.env.MODE === 'mock'
}

function json(status: number, body: object): Response {
    return new Response(JSON.stringify(body), {
        status,
        headers: {
            'Content-Type': 'application/json',
            'Cache-Control': 'no-store',
        },
    })
}

function unavailable(): Response {
    return json(404, { code: 'lab_not_available' })
}

function invalid(code: string): Response {
    return json(400, { code })
}

function isRecord(
    value: unknown,
): value is Record<string, unknown> {
    return typeof value === 'object' &&
        value !== null &&
        !Array.isArray(value)
}

function publicView(labId: string): StudentLabView {
    return {
        labId,
        title: 'Osnove kontrole pristupa',
        goal: 'Razlikovanje autentikacije i autorizacije.',
        tasks: [
            {
                taskId: 'task-1',
                order: 1,
                prompt:
                    'Objasni razliku između autentikacije i autorizacije.',
                options: [],
            },
            {
                taskId: 'task-2',
                order: 2,
                prompt:
                    'Navedi primer provere pristupa laboratoriji.',
                options: [],
            },
        ],
    }
}

function saveMockKey(
    labId: string,
    body: unknown,
): Response {
    if (!isRecord(body) || !Array.isArray(body.answers)) {
        return invalid('key.missing_task')
    }

    const remaining = new Set(
        publicView(labId).tasks.map(task => task.taskId),
    )
    const seen = new Set<string>()

    for (const answer of body.answers) {
        if (
            !isRecord(answer) ||
            typeof answer.taskId !== 'string' ||
            answer.taskId.trim() === ''
        ) {
            return invalid('key.unknown_task')
        }

        const taskId = answer.taskId.trim()

        if (seen.has(taskId)) {
            return invalid('key.duplicate_task')
        }

        seen.add(taskId)

        if (!remaining.delete(taskId)) {
            return invalid('key.unknown_task')
        }

        if (
            typeof answer.expectedAnswer !== 'string' ||
            answer.expectedAnswer.trim() === ''
        ) {
            return invalid('key.empty_answer')
        }

        if (answer.expectedAnswer.length > 4096) {
            return invalid('key.answer_too_long')
        }
    }

    if (remaining.size !== 0) {
        return invalid('key.missing_task')
    }

    // Mock pamti samo da je unet potpun ključ, nikad odgovore.
    labsWithCompleteKey.add(labId)

    return new Response(null, {
        status: 204,
        headers: { 'Cache-Control': 'no-store' },
    })
}

export function handleLabMock(
    input: string,
    init: RequestInit = {},
): Response | undefined {
    if (!isMockMode()) {
        return undefined
    }

    const path = new URL(input, 'http://mock').pathname
    const match = path.match(
        /^\/api\/labs\/([^/]+)\/(student-view|preview|evaluator-key)$/,
    )

    if (!match) {
        return undefined
    }

    const labId = match[1]
    const action = match[2]
    const method = (init.method || 'GET').toUpperCase()

    if (
        (action === 'evaluator-key' && method !== 'PUT') ||
        (action !== 'evaluator-key' && method !== 'GET')
    ) {
        return json(405, { code: 'method_not_allowed' })
    }

    const userId = new Headers(init.headers).get('X-Stub-User')

    if (!userId) {
        return json(401, { code: 'unauthenticated' })
    }

    const state = states.get(labId)

    if (state === undefined) {
        return unavailable()
    }

    if (action === 'evaluator-key') {
        if (userId !== TEACHER_ID) {
            return unavailable()
        }

        if (state !== 'Draft') {
            return json(409, { code: 'lab.published' })
        }

        let body: unknown

        try {
            body = JSON.parse(String(init.body))
        } catch {
            return invalid('key.invalid_request')
        }

        return saveMockKey(labId, body)
    }

    if (action === 'preview') {
        if (userId !== TEACHER_ID) {
            return unavailable()
        }

        return json(200, {
            isPreview: true,
            state,
            view: publicView(labId),
        })
    }

    if (
        state !== 'Published' ||
        (userId !== STUDENT_ID && userId !== TEACHER_ID)
    ) {
        return unavailable()
    }

    return json(200, publicView(labId))
}

// Pomoćnik za simulaciju objave i arhiviranja u mock proverama.
// Ne dodaje novu HTTP rutu za objavu.
export function setMockLabState(
    labId: string,
    next: LabState,
): boolean {
    if (!isMockMode()) {
        return false
    }

    const current = states.get(labId)

    if (current === undefined) {
        return false
    }

    if (current === next) {
        return true
    }

    if (
        current === 'Draft' &&
        next === 'Published' &&
        labsWithCompleteKey.has(labId)
    ) {
        states.set(labId, next)
        return true
    }

    if (current === 'Published' && next === 'Archived') {
        states.set(labId, next)
        return true
    }

    return false
}

export function resetLabMock(): void {
    states.clear()
    states.set(PUBLISHED_LAB_ID, 'Published')
    states.set(DRAFT_LAB_ID, 'Draft')

    labsWithCompleteKey.clear()
    labsWithCompleteKey.add(PUBLISHED_LAB_ID)
}