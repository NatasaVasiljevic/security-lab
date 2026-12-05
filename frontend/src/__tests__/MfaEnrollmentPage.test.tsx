// IDN-06 / US-20: MFA enrollment screen, one positive and one negative scenario.
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { QRCodeSVG } from 'qrcode.react'
import { MemoryRouter, useLocation } from 'react-router-dom'
import { afterEach, expect, it, vi } from 'vitest'
import App from '../App'
import { MFA_MESSAGES } from '../components/mfa/mfaMessages'

const SECRET = 'JBSWY3DPEHPK3PXP'
const URI = 'otpauth://totp/Security%20Lab:a%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=Security%20Lab'
const KEY = 'JBSW Y3DP EHPK 3PXP'
const ENROLL = '/api/auth/mfa/enroll'
const CONFIRM = '/api/auth/mfa/enroll/confirm'
const ME = '/api/auth/me'

const json = (status: number, body: object = {}) => new Response(JSON.stringify(body), { status })
const active = () => json(200, { userId: 'u', level: 'Active' })
const enrolled = () => json(200, { uri: URI })
const pending = () => json(409, { code: 'mfa_enrollment_pending' })
const refused = () => json(401, { code: 'invalid_mfa' })

/** The fake API. A test may replace a route while it runs. */
function fakeApi(overrides: Record<string, () => Response> = {}) {
    const routes: Record<string, () => Response> = {
        [ME]: active, '/api/auth/csrf': () => json(200, { token: 't' }),
        [ENROLL]: enrolled, [CONFIRM]: () => json(200), ...overrides,
    }
    const fetchMock = vi.fn(async (input: RequestInfo | URL, _init?: RequestInit) =>
        routes[String(input)]?.() ?? json(404))
    vi.stubGlobal('fetch', fetchMock)
    const bodies = (path: string) => fetchMock.mock.calls
        .filter(([input]) => String(input) === path).map(([, init]) => JSON.parse(String(init?.body)))
    return { routes, bodies }
}

function Address() {
    const { pathname, search, hash } = useLocation()
    return <output data-testid="address">{pathname + search + hash}</output>
}

const openPage = () => render(<MemoryRouter initialEntries={['/account/mfa']}><App /><Address /></MemoryRouter>)
const type = (label: string, value: string) =>
    fireEvent.change(screen.getByLabelText(label), { target: { value } })
const press = (name: string) => fireEvent.click(screen.getByRole('button', { name }))
const alertText = async () => (await screen.findByRole('alert')).textContent

async function startSetup(name = 'Start setup') {
    await screen.findByRole('button', { name })
    type('Current password', 'my password')
    press(name)
}

async function submitCode() {
    await startSetup()
    await screen.findByText(KEY)
    type('6-digit code', '123456')
    press('Enable')
}

/** Focus moves in a passive effect, which can run after `findBy*` has already seen the element. */
const expectFocus = (element: Element) => waitFor(() => expect(document.activeElement).toBe(element))

const qrPaths = (svg: Element) => Array.from(svg.querySelectorAll('path'), path => path.getAttribute('d'))

afterEach(() => { cleanup(); vi.unstubAllGlobals(); localStorage.clear(); sessionStorage.clear() })


it('a correct code enables MFA, and the secret never leaves the screen', async () => {
    const api = fakeApi()
    openPage()
    await startSetup()
    const qr = await screen.findByRole('img', { name: 'QR code for your authenticator app' })
    await expectFocus(screen.getByRole('heading', { name: '1. Add the account to your app' }))
    const expected = render(<QRCodeSVG value={URI} size={208} marginSize={4} />).container
    expect(qrPaths(qr)).toEqual(qrPaths(expected))
    const stored = () => JSON.stringify([{ ...localStorage }, { ...sessionStorage }, history.state,
        location.href, screen.getByTestId('address').textContent])
    expect(stored()).not.toContain(SECRET)

    type('6-digit code', '123456')
    press('Enable')

    const enabledMessage = await screen.findByText(MFA_MESSAGES.enabled)
    await expectFocus(enabledMessage)
    expect(api.bodies(ENROLL)).toEqual([{ password: 'my password' }])
    expect(api.bodies(CONFIRM)).toEqual([{ code: '123456' }])
    expect(screen.queryByText(KEY)).toBeNull()
    expect(stored()).not.toContain(SECRET)
})

it('a wrong code does not enable MFA and shows a message', async () => {
    fakeApi({ [CONFIRM]: refused })
    openPage()
    await submitCode()

    expect(await alertText()).toBe(MFA_MESSAGES.invalidCode)
    expect(screen.queryByText(MFA_MESSAGES.enabled)).toBeNull()
    expect(screen.getByText(KEY)).toBeTruthy()
})

it('a wrong password shows a message, keeps the user signed in and clears the field', async () => {
    fakeApi({ [ENROLL]: refused })
    openPage()
    await startSetup()

    expect(await alertText()).toBe(MFA_MESSAGES.wrongPassword)
    expect((screen.getByLabelText('Current password') as HTMLInputElement).value).toBe('')
})

it('an empty password sends nothing', async () => {
    const api = fakeApi()
    openPage()
    fireEvent.click(await screen.findByRole('button', { name: 'Start setup' }))

    expect(await alertText()).toBe(MFA_MESSAGES.missingPassword)
    expect(api.bodies(ENROLL)).toEqual([])
})

it.each([ENROLL, CONFIRM])('a dead session on %s returns to the login screen', async path => {
    const api = fakeApi({ [path]: () => { api.routes[ME] = () => json(401); return refused() } })
    openPage()
    await (path === ENROLL ? startSetup() : submitCode())

    await screen.findByRole('heading', { name: 'Log in' })
    expect(screen.queryByText(KEY)).toBeNull()
})

it('an unavailable session check is not reported as a wrong code', async () => {
    const api = fakeApi({ [CONFIRM]: () => { api.routes[ME] = () => json(503); return refused() } })
    openPage()
    await submitCode()

    expect(await alertText()).toBe(MFA_MESSAGES.error)
    expect((screen.getByLabelText('6-digit code') as HTMLInputElement).value).toBe('123456')
})

it.each([
    [ENROLL, 403, 'csrf_invalid', MFA_MESSAGES.csrf],
    [CONFIRM, 403, 'csrf_invalid', MFA_MESSAGES.csrf],
    [ENROLL, 403, 'forbidden', MFA_MESSAGES.forbidden],
    [ENROLL, 503, 'mfa_unavailable', MFA_MESSAGES.unavailable],
    [CONFIRM, 503, 'mfa_unavailable', MFA_MESSAGES.unavailable],
])('%s answering %i %s shows the matching message', async (path, status, code, message) => {
    fakeApi({ [path]: () => json(status, { code, message: '<img src=x onerror="alert(1)">' }) })
    openPage()
    await (path === ENROLL ? startSetup() : submitCode())

    expect(await alertText()).toBe(message)
})

it('an account with MFA already enabled gets no key', async () => {
    fakeApi({ [ENROLL]: () => json(409, { code: 'mfa_already_enabled' }) })
    openPage()
    await startSetup()

    await screen.findByText(MFA_MESSAGES.alreadyEnabled)
    expect(screen.queryByLabelText('6-digit code')).toBeNull()
})

it('starting again during a pending setup says that it is still in progress', async () => {
    fakeApi({ [ENROLL]: pending })
    openPage()
    await startSetup()
    const pendingMessage = await screen.findByText(MFA_MESSAGES.pending)
    await expectFocus(pendingMessage)

    await startSetup('Start again')

    expect(await alertText()).toBe(MFA_MESSAGES.stillPending)
})

it('a refused second setup keeps the key that is on screen', async () => {
    const api = fakeApi()
    openPage()
    await startSetup()
    await screen.findByText(KEY)
    api.routes[ENROLL] = pending

    await startSetup('Start again')

    expect(await alertText()).toBe(MFA_MESSAGES.stillValid)
    expect(screen.getByText(KEY)).toBeTruthy()
})

it('a double submit starts only one setup', async () => {
    const api = fakeApi()
    openPage()
    await screen.findByRole('button', { name: 'Start setup' })
    type('Current password', 'my password')
    const form = screen.getByLabelText('Current password').closest('form')!

    act(() => { fireEvent.submit(form); fireEvent.submit(form) })

    await screen.findByText(KEY)
    expect(api.bodies(ENROLL)).toHaveLength(1)
})

it('closing the screen drops the secret', async () => {
    fakeApi()
    const first = openPage()
    await startSetup()
    await screen.findByText(KEY)

    first.unmount()
    openPage()

    await screen.findByRole('button', { name: 'Start setup' })
    expect(screen.queryByText(KEY)).toBeNull()
})
