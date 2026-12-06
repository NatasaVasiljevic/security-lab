import {
    act,
    cleanup,
    fireEvent,
    render,
    screen,
    waitFor,
} from '@testing-library/react'
import { useState } from 'react'
import {
    afterEach,
    describe,
    expect,
    it,
    vi,
} from 'vitest'
import { apiFetch } from '../../auth/apiClient'
import { BACKUP_CODE_ENDPOINTS } from '../../api/backupCodes'
import BackupCodesPanel from './BackupCodesPanel'
import MfaVerificationForm from '../MfaVerificationForm'

vi.mock('../../auth/apiClient', () => ({
    apiFetch: vi.fn(),
}))

vi.mock('../../auth/AuthContext', () => ({
    useAuth: () => ({ request: apiFetch }),
}))

const request = vi.mocked(apiFetch)

const PASSWORD = 'TestPassword123!'
const CODE = '01234567-89ABCDEF-01234567-89ABCDEF'

const CODES = Array.from({ length: 10 }, (_, index) =>
    `${index.toString(16).toUpperCase().padStart(8, '0')}-89ABCDEF-01234567-89ABCDEF`,
)

const clipboardDescriptor =
    Object.getOwnPropertyDescriptor(navigator, 'clipboard')

const json = (status: number, body: object = {}) =>
    new Response(JSON.stringify(body), { status })

afterEach(() => {
    cleanup()
    vi.restoreAllMocks()
    vi.resetAllMocks()

    if (clipboardDescriptor) {
        Object.defineProperty(
            navigator,
            'clipboard',
            clipboardDescriptor,
        )
    } else {
        Reflect.deleteProperty(navigator, 'clipboard')
    }
})

function prepareGeneration() {
    const onClose = vi.fn()

    render(<BackupCodesPanel onClose={onClose} />)

    const password = screen.getByLabelText(
        'Current password',
    ) as HTMLInputElement

    const confirmation = screen.getByRole('checkbox')

    const submit = screen.getByRole('button', {
        name: 'Generate new backup codes',
    }) as HTMLButtonElement

    return {
        onClose,
        password,
        confirmation,
        submit,
    }
}

function authorizeGeneration() {
    const controls = prepareGeneration()

    fireEvent.change(controls.password, {
        target: { value: PASSWORD },
    })

    fireEvent.click(controls.confirmation)

    return controls
}

describe('Backup code generation UI', () => {
    it('requires a password and explicit confirmation', () => {
        const { password, confirmation, submit } =
            prepareGeneration()

        expect(submit.disabled).toBe(true)

        fireEvent.change(password, {
            target: { value: PASSWORD },
        })

        expect(submit.disabled).toBe(true)

        fireEvent.click(confirmation)

        expect(submit.disabled).toBe(false)
        expect(request).not.toHaveBeenCalled()
    })

    it('displays generated codes without storing them in web storage', async () => {
        const storageWrite = vi.spyOn(
            Storage.prototype,
            'setItem',
        )

        request.mockResolvedValueOnce(
            json(200, { codes: CODES }),
        )

        const { password, submit } = authorizeGeneration()

        fireEvent.click(submit)

        expect(password.value).toBe('')

        await screen.findByRole('list', {
            name: 'Generated backup codes',
        })

        expect(screen.getAllByRole('listitem')).toHaveLength(10)

        for (const code of CODES) {
            expect(screen.getByText(code)).toBeTruthy()
        }

        expect(request).toHaveBeenCalledOnce()
        expect(storageWrite).not.toHaveBeenCalled()

        expect(request).toHaveBeenCalledWith(
            BACKUP_CODE_ENDPOINTS.generate,
            expect.objectContaining({
                method: 'POST',
                cache: 'no-store',
                body: JSON.stringify({
                    currentPassword: PASSWORD,
                }),
            }),
        )
    })

    it('hides codes permanently when the user finishes', async () => {
        request.mockResolvedValueOnce(
            json(200, { codes: CODES }),
        )

        const { submit, onClose } = authorizeGeneration()

        fireEvent.click(submit)

        await screen.findByText(CODES[0])

        fireEvent.click(screen.getByRole('button', {
            name: 'Done - hide codes',
        }))

        expect(screen.queryByText(CODES[0])).toBeNull()
        expect(onClose).toHaveBeenCalledOnce()
    })

    it('copies codes only following an explicit user action', async () => {
        const writeText = vi.fn().mockResolvedValue(undefined)

        Object.defineProperty(navigator, 'clipboard', {
            configurable: true,
            value: { writeText },
        })

        request.mockResolvedValueOnce(
            json(200, { codes: CODES }),
        )

        const { submit } = authorizeGeneration()

        fireEvent.click(submit)

        await screen.findByText(CODES[0])

        expect(writeText).not.toHaveBeenCalled()

        fireEvent.click(screen.getByRole('button', {
            name: 'Copy all codes',
        }))

        await waitFor(() => {
            expect(writeText).toHaveBeenCalledOnce()
            expect(writeText).toHaveBeenCalledWith(
                CODES.join('\n'),
            )
        })
    })

    it('clears the password and hides server error details', async () => {
        request.mockResolvedValueOnce(
            json(503, {
                message: 'Internal database details',
            }),
        )

        const { password, submit } = authorizeGeneration()

        fireEvent.click(submit)

        const alert = await screen.findByRole('alert')

        expect(alert.textContent).toContain(
            'temporarily unavailable',
        )

        expect(alert.textContent).not.toContain(
            'Internal database details',
        )

        expect(password.value).toBe('')
        expect(screen.queryByText(CODES[0])).toBeNull()
    })

    it('prevents duplicate generation and closing during a request', async () => {
        let resolveResponse: (response: Response) => void =
            () => {}

        request.mockReturnValueOnce(
            new Promise<Response>(resolve => {
                resolveResponse = resolve
            }),
        )

        const { submit, onClose } = authorizeGeneration()

        const form = submit.closest('form') as HTMLFormElement

        fireEvent.submit(form)
        fireEvent.submit(form)

        expect(request).toHaveBeenCalledOnce()

        const back = screen.getByRole('button', {
            name: 'Back',
        }) as HTMLButtonElement

        expect(back.disabled).toBe(true)

        fireEvent.click(back)

        expect(onClose).not.toHaveBeenCalled()

        await act(async () => {
            resolveResponse(json(200, { codes: CODES }))
        })

        expect(screen.getByText(CODES[0])).toBeTruthy()
    })

    it('clears displayed codes when leaving the document', async () => {
        request.mockResolvedValueOnce(
            json(200, { codes: CODES }),
        )

        const { submit } = authorizeGeneration()

        fireEvent.click(submit)

        await screen.findByText(CODES[0])

        act(() => {
            window.dispatchEvent(new Event('pagehide'))
        })

        expect(screen.queryByText(CODES[0])).toBeNull()
    })

    it('ignores a generation response received after pagehide', async () => {
        let resolveResponse: (response: Response) => void =
            () => {}

        request.mockReturnValueOnce(
            new Promise<Response>(resolve => {
                resolveResponse = resolve
            }),
        )

        const { submit } = authorizeGeneration()

        fireEvent.click(submit)

        act(() => {
            window.dispatchEvent(new Event('pagehide'))
        })

        await act(async () => {
            resolveResponse(json(200, { codes: CODES }))
        })

        expect(screen.queryByText(CODES[0])).toBeNull()
    })
})

function prepareVerification() {
    const onSuccess = vi.fn(async () => {})
    const onAttempt = vi.fn()
    const onSessionExpired = vi.fn()

    function Harness() {
        const [error, setError] = useState('')
        const [verifying, setVerifying] = useState(false)

        return <MfaVerificationForm
            onSuccess={onSuccess}
            onAttempt={onAttempt}
            onSessionExpired={onSessionExpired}
            onVerifyingChange={setVerifying}
            error={error}
            onErrorChange={setError}
            verifying={verifying}
        />
    }

    render(<Harness />)

    fireEvent.click(screen.getByRole('button', {
        name: 'Use a backup code',
    }))

    const input = screen.getByLabelText(
        'Backup code:',
    ) as HTMLInputElement

    const submit = screen.getByRole('button', {
        name: 'Verify backup code',
    }) as HTMLButtonElement

    return {
        input,
        submit,
        onSuccess,
        onAttempt,
        onSessionExpired,
    }
}

describe('Backup code verification UI', () => {
    it('does not submit an invalid backup code', () => {
        const { input, submit } = prepareVerification()

        fireEvent.change(input, {
            target: { value: '123456' },
        })

        expect(submit.disabled).toBe(true)

        fireEvent.submit(
            submit.closest('form') as HTMLFormElement,
        )

        expect(request).not.toHaveBeenCalled()
    })

    it('verifies a valid backup code and completes authentication', async () => {
        request.mockResolvedValueOnce(json(200))

        const { input, submit, onSuccess, onAttempt } =
            prepareVerification()

        fireEvent.change(input, {
            target: { value: CODE.toLowerCase() },
        })

        fireEvent.click(submit)

        await waitFor(() => {
            expect(onSuccess).toHaveBeenCalledOnce()
        })

        expect(onAttempt).toHaveBeenCalledOnce()
        expect(input.value).toBe('')

        expect(request).toHaveBeenCalledWith(
            BACKUP_CODE_ENDPOINTS.verify,
            expect.objectContaining({
                method: 'POST',
                body: JSON.stringify({ code: CODE }),
            }),
        )
    })

    it('clears a rejected code without completing login', async () => {
        request.mockResolvedValueOnce(
            json(401, { code: 'invalid_mfa' }),
        )

        const { input, submit, onSuccess } =
            prepareVerification()

        fireEvent.change(input, {
            target: { value: CODE },
        })

        fireEvent.click(submit)

        const alert = await screen.findByRole('alert')

        expect(alert.textContent).toContain(
            'backup code was not accepted',
        )

        expect(input.value).toBe('')
        expect(onSuccess).not.toHaveBeenCalled()
    })

    it('returns to sign-in when the pending session expires', async () => {
        request.mockResolvedValueOnce(
            json(401, { code: 'session_invalid' }),
        )

        const {
            input,
            submit,
            onSuccess,
            onSessionExpired,
        } = prepareVerification()

        fireEvent.change(input, {
            target: { value: CODE },
        })

        fireEvent.click(submit)

        await waitFor(() => {
            expect(onSessionExpired).toHaveBeenCalledOnce()
        })

        expect(onSuccess).not.toHaveBeenCalled()
    })

    it('clears the backup code when switching verification methods', () => {
        const { input } = prepareVerification()

        fireEvent.change(input, {
            target: { value: CODE },
        })

        fireEvent.click(screen.getByRole('button', {
            name: 'Use authenticator code',
        }))

        expect(screen.getByLabelText(
            'Authenticator code digit 1 of 6',
        )).toBeTruthy()

        fireEvent.click(screen.getByRole('button', {
            name: 'Use a backup code',
        }))

        const newInput = screen.getByLabelText(
            'Backup code:',
        ) as HTMLInputElement

        expect(newInput.value).toBe('')
        expect(request).not.toHaveBeenCalled()
    })

    it('prevents duplicate verification and switching while busy', async () => {
        let resolveResponse: (response: Response) => void =
            () => {}

        request.mockReturnValueOnce(
            new Promise<Response>(resolve => {
                resolveResponse = resolve
            }),
        )

        const { input, submit, onSuccess } =
            prepareVerification()

        fireEvent.change(input, {
            target: { value: CODE },
        })

        const form = submit.closest('form') as HTMLFormElement

        fireEvent.submit(form)
        fireEvent.submit(form)

        expect(request).toHaveBeenCalledOnce()

        const switchButton = screen.getByRole('button', {
            name: 'Use authenticator code',
        }) as HTMLButtonElement

        expect(switchButton.disabled).toBe(true)

        await act(async () => {
            resolveResponse(json(200))
        })

        expect(onSuccess).toHaveBeenCalledOnce()
    })
})