// IDN-06 / US-20: MFA enrollment screen, one positive and one negative scenario.
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { afterEach, expect, it, vi } from 'vitest'
import App from '../App'
import { MFA_MESSAGES } from '../components/mfa/mfaMessages'

const URI = 'otpauth://totp/Security%20Lab:a%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=Security%20Lab'
const KEY = 'JBSW Y3DP EHPK 3PXP'

const json = (status: number, body?: unknown) =>
    new Response(body === undefined ? null : JSON.stringify(body), { status })

async function submitCode(confirm: () => Response) {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
        switch (String(input)) {
            case '/api/auth/me': return json(200, { userId: 'u', level: 'Active' })
            case '/api/auth/csrf': return json(200, { token: 't' })
            case '/api/auth/mfa/enroll': return json(200, { uri: URI })
            case '/api/auth/mfa/enroll/confirm': return confirm()
            default: throw new Error(`Unexpected request: ${String(input)}`)
        }
    }))
    render(<MemoryRouter initialEntries={['/account/mfa']}><App /></MemoryRouter>)
    fireEvent.click(await screen.findByRole('button', { name: 'Start setup' }))
    await screen.findByRole('img', { name: 'QR code for your authenticator app' })
    expect(screen.getByText(KEY)).toBeTruthy()
    fireEvent.change(screen.getByLabelText('6-digit code'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Enable' }))
}

afterEach(() => { cleanup(); vi.unstubAllGlobals() })

it('a correct code enables MFA and removes the key from the screen', async () => {
    await submitCode(() => json(200))

    await screen.findByText(MFA_MESSAGES.enabled)
    expect(screen.queryByText(KEY)).toBeNull()
    expect(localStorage.length).toBe(0)
})

it('a wrong code does not enable MFA and shows a message', async () => {
    await submitCode(() => json(401, { code: 'invalid_mfa' }))

    expect((await screen.findByRole('alert')).textContent).toBe(MFA_MESSAGES.invalidCode)
    expect(screen.queryByText(MFA_MESSAGES.enabled)).toBeNull()
    expect(screen.getByText(KEY)).toBeTruthy()
})
