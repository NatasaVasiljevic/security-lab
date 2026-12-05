export type StudentTaskView = {
    taskId: string
    order: number
    prompt: string
    options: string[]
}

export type StudentLabView = {
    labId: string
    title: string
    goal: string
    tasks: StudentTaskView[]
}

export type LabState = 'Draft' | 'Published' | 'Archived'

export type LabPreviewResponse = {
    isPreview: boolean
    state: LabState
    view: StudentLabView
}

export type EvaluatorKeyAnswerInput = {
    taskId: string
    expectedAnswer: string
}

export type SaveEvaluatorKeyRequest = {
    answers: EvaluatorKeyAnswerInput[]
}