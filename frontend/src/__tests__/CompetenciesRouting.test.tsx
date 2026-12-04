import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import { MemoryRouter, useLocation, useNavigate } from 'react-router-dom'
import App from '../App'

const laboratoryId = '30000000-0000-0000-0000-000000000001'
const path = `/laboratories/${laboratoryId}/competencies`
const user = { userId: '10000000-0000-0000-0000-000000000001', level: 'Active' }

function LocationProbe() {
  const location = useLocation()
  return <output aria-label="Trenutna putanja">{location.pathname}</output>
}

type ServerOptions = {
  mfaRequired?: boolean
  mfaEnrollmentRequired?: boolean
  logoutStatus?: number
  verificationResponse?: () => Response | Promise<Response>
  failMeAfterVerification?: boolean
  sessionRefreshResponse?: () => Promise<Response>
  meResponse?: (call: number) => Response | Promise<Response>
  expireOnFirstCompetencyRequest?: boolean
}

function server(initiallyAuthenticated: boolean, options: ServerOptions = {}) {
  let authenticated = initiallyAuthenticated
  let mfaVerified = false
  let meCalls = 0
  let expireCompetencySession = options.expireOnFirstCompetencyRequest
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status })
    if (url === '/api/auth/me') {
      meCalls += 1
      if (options.meResponse) return options.meResponse(meCalls)
      if (options.sessionRefreshResponse && mfaVerified) return options.sessionRefreshResponse()
      if (options.failMeAfterVerification && mfaVerified) return json(503, { code: 'session_unavailable' })
      return json(authenticated ? 200 : 401, authenticated ? user : {})
    }
    if (url === '/api/auth/login' && init?.method === 'POST') {
      authenticated = !options.mfaRequired && !options.mfaEnrollmentRequired
      return json(200, {
        userId: user.userId,
        mfaRequired: options.mfaRequired ?? false,
        mfaEnrollmentRequired: options.mfaEnrollmentRequired ?? false
      })
    }
    if (url === '/api/auth/mfa/verify' && init?.method === 'POST') {
      if (options.verificationResponse) {
        const response = await options.verificationResponse()
        if (response.ok) {
          authenticated = true
          mfaVerified = true
        }
        return response
      }
      authenticated = true
      mfaVerified = true
      return json(200, {})
    }
    if (url === '/api/auth/logout' && init?.method === 'POST') {
      if (options.logoutStatus) return json(options.logoutStatus, { code: 'logout_unavailable' })
      authenticated = false
      return json(200, {})
    }
    if (url === `/api${path}`) {
      if (expireCompetencySession) {
        expireCompetencySession = false
        authenticated = false
        return json(401, { code: 'session_invalid' })
      }
      return json(200, {
        laboratoryId, laboratoryTitle: 'Laboratorija za proveru rutiranja', canManage: false, competencies: [],
      })
    }
    expect.fail(`Unexpected request: ${url}`)
  })
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

function ProtectedNavigation() {
  const navigate = useNavigate()
  return <button type="button" onClick={() => navigate(path)}>Open protected page</button>
}

function LoginNavigation() {
  const navigate = useNavigate()
  return <>
    <button type="button" onClick={() => navigate('/')}>Go home</button>
    <button type="button" onClick={() => navigate('/login')}>Go to login</button>
  </>
}

function openPage(initialPath: string | { pathname: string; state?: unknown } = path) {
  render(<MemoryRouter initialEntries={[initialPath]}><App /><LocationProbe /><ProtectedNavigation /><LoginNavigation /></MemoryRouter>)
}

afterEach(() => { cleanup(); vi.unstubAllGlobals() })

it('requires a real session and returns to the requested competency page after login', async () => {
  const fetchMock = server(false)
  openPage()
  await screen.findByRole('heading', { name: 'Log in' })
  expect(screen.queryByText('Sesija je istekla.')).toBeNull()
  expect(fetchMock.mock.calls.some(([url]) => String(url).includes('/competencies'))).toBe(false)
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))
  await screen.findByRole('heading', { name: 'Laboratorija za proveru rutiranja' })
  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe(path)
})

it('waits for the initial session check before showing the login form', async () => {
  let resolveInitialCheck: (response: Response) => void = () => {}
  const initialCheck = new Promise<Response>(resolve => { resolveInitialCheck = resolve })
  server(false, {
    meResponse: call => call === 1 ? initialCheck : new Response(null, { status: 401 })
  })
  openPage('/login')

  expect(await screen.findByText('Checking session…')).not.toBeNull()
  expect(screen.queryByLabelText('Password:')).toBeNull()
  await act(async () => resolveInitialCheck(new Response(null, { status: 401 })))
  expect(await screen.findByLabelText('Password:')).not.toBeNull()
})

it('shows a completion status while waiting for session refresh after password login', async () => {
  let resolveSessionRefresh: (response: Response) => void = () => {}
  const sessionRefresh = new Promise<Response>(resolve => { resolveSessionRefresh = resolve })
  const fetchMock = server(false, {
    meResponse: call => call === 1
      ? new Response(null, { status: 401 })
      : sessionRefresh
  })
  openPage('/login')
  await screen.findByLabelText('Password:')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))

  expect(await screen.findByText('Completing sign-in…')).not.toBeNull()
  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe('/login')
  expect(screen.queryByLabelText('Password:')).toBeNull()
  await act(async () => resolveSessionRefresh(new Response(JSON.stringify(user), { status: 200 })))

  await screen.findByRole('heading', { name: 'Security Lab' })
  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe('/access-demo')
  expect(fetchMock.mock.calls.filter(([url]) => String(url) === '/api/auth/me')).toHaveLength(2)
})

it('rejects protocol-relative requested paths and uses the safe default redirect', async () => {
  server(false)
  openPage({ pathname: '/login', state: { from: '//example.test/account/sessions' } })
  await screen.findByLabelText('Password:')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))

  await screen.findByRole('heading', { name: 'Security Lab' })
  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe('/access-demo')
})

it('removes the protected competency page after logout', async () => {
  server(true)
  openPage()
  await screen.findByRole('heading', { name: 'Laboratorija za proveru rutiranja' })
  fireEvent.click(screen.getByRole('button', { name: 'Log out' }))
  await screen.findByRole('heading', { name: 'Log in' })
  expect(screen.queryByText('Sesija je istekla.')).toBeNull()
  expect(screen.queryByRole('heading', { name: 'Laboratorija za proveru rutiranja' })).toBeNull()
  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe('/login')
})

it('explains an expired PRG-04 session on the login page and returns after sign-in', async () => {
  server(true, { expireOnFirstCompetencyRequest: true })
  openPage()
  await screen.findByRole('heading', { name: 'Log in' })

  expect(screen.getByRole('alert').textContent).toBe('Sesija je istekla. Prijavite se ponovo.')
  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe('/login')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))

  await screen.findByRole('heading', { name: 'Laboratorija za proveru rutiranja' })
  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe(path)
  expect(screen.queryByText('Sesija je istekla.')).toBeNull()
})

it('keeps MFA pending and blocks protected routes after direct navigation', async () => {
  const fetchMock = server(false, { mfaRequired: true })
  openPage('/login')
  await screen.findByRole('heading', { name: 'Log in' })
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))
  await screen.findByLabelText('Authenticator code digit 1 of 6')

  fireEvent.click(screen.getByRole('button', { name: 'Open protected page' }))
  await waitFor(() => {
    expect(screen.getByLabelText('Trenutna putanja').textContent).toBe('/login')
    expect(screen.getByLabelText('Authenticator code digit 1 of 6')).not.toBeNull()
  })
  expect(fetchMock.mock.calls.some(([url]) => String(url).includes('/competencies'))).toBe(false)

  fireEvent.click(screen.getByRole('button', { name: 'Start sign-in again' }))
  await screen.findByLabelText('Password:')
  expect(fetchMock.mock.calls.some(([url]) => String(url) === '/api/auth/logout')).toBe(true)
})

it('completes MFA and returns to the originally requested protected page', async () => {
  const fetchMock = server(false, { mfaRequired: true })
  openPage()
  await screen.findByLabelText('Password:')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))
  await screen.findByLabelText('Authenticator code digit 1 of 6')

  fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
  fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))
  await screen.findByRole('heading', { name: 'Laboratorija za proveru rutiranja' })

  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe(path)
  expect(fetchMock.mock.calls.some(([url, init]) =>
    String(url) === '/api/auth/mfa/verify' && init?.method === 'POST')).toBe(true)

  fireEvent.click(screen.getByRole('button', { name: 'Log out' }))
  await screen.findByLabelText('Password:')
})

it('shows enrollment-required guidance instead of requesting a TOTP code', async () => {
  const fetchMock = server(false, { mfaRequired: true, mfaEnrollmentRequired: true })
  openPage('/login')
  await screen.findByLabelText('Password:')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))

  expect(await screen.findByRole('heading', { name: 'MFA setup required' })).not.toBeNull()
  expect(screen.queryByLabelText('Authenticator code digit 1 of 6')).toBeNull()
  expect(fetchMock.mock.calls.some(([url]) => String(url) === '/api/auth/mfa/verify')).toBe(false)
})

it('returns to password sign-in after restart logout fails, and clears that error on retry', async () => {
  const fetchMock = server(false, { mfaRequired: true, logoutStatus: 503 })
  openPage('/login')
  await screen.findByLabelText('Password:')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))
  await screen.findByLabelText('Authenticator code digit 1 of 6')

  const restart = screen.getByRole('button', { name: 'Start sign-in again' })
  fireEvent.click(restart)
  fireEvent.click(restart)
  await screen.findByLabelText('Password:')
  expect(screen.getByRole('alert').textContent).toContain('Could not end the previous sign-in')
  expect(fetchMock.mock.calls.filter(([url]) => String(url) === '/api/auth/logout')).toHaveLength(1)

  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))
  await screen.findByLabelText('Authenticator code digit 1 of 6')
  expect(screen.queryByRole('alert')).toBeNull()
})

it('keeps MFA pending until session refresh finishes', async () => {
  let resolveSessionRefresh: (response: Response) => void = () => {}
  const sessionRefresh = new Promise<Response>(resolve => { resolveSessionRefresh = resolve })
  const fetchMock = server(false, {
    mfaRequired: true,
    sessionRefreshResponse: () => sessionRefresh
  })
  openPage()
  await screen.findByLabelText('Password:')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))
  await screen.findByLabelText('Authenticator code digit 1 of 6')
  fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
  fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))

  await waitFor(() => {
    expect(fetchMock.mock.calls.filter(([url]) => String(url) === '/api/auth/me')).toHaveLength(2)
  })
  expect(screen.getByLabelText('Authenticator code digit 1 of 6')).not.toBeNull()
  expect(screen.queryByLabelText('Password:')).toBeNull()

  await act(async () => resolveSessionRefresh(new Response(JSON.stringify(user), { status: 200 })))
  await screen.findByRole('heading', { name: 'Laboratorija za proveru rutiranja' })
  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe(path)
})

it('shows recovery guidance if session refresh fails after MFA verification', async () => {
  server(false, { mfaRequired: true, failMeAfterVerification: true })
  openPage('/login')
  await screen.findByLabelText('Password:')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))
  await screen.findByLabelText('Authenticator code digit 1 of 6')
  fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
  fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))

  await screen.findByLabelText('Password:')
  expect(screen.getByRole('alert').textContent).toContain('session could not be verified')
})

it('does not allow restarting sign-in while MFA verification is in flight', async () => {
  let resolveVerification: (response: Response) => void = () => {}
  const verification = new Promise<Response>(resolve => { resolveVerification = resolve })
  const fetchMock = server(false, {
    mfaRequired: true,
    verificationResponse: () => verification
  })
  openPage()
  await screen.findByLabelText('Password:')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))
  await screen.findByLabelText('Authenticator code digit 1 of 6')

  fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
  fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))
  const restart = await screen.findByRole('button', { name: 'Start sign-in again' }) as HTMLButtonElement
  await waitFor(() => expect(restart.disabled).toBe(true))
  fireEvent.click(restart)
  expect(fetchMock.mock.calls.some(([url]) => String(url) === '/api/auth/logout')).toBe(false)
  expect(screen.getByLabelText('Authenticator code digit 1 of 6')).not.toBeNull()

  await act(async () => resolveVerification(new Response(null, { status: 200 })))
  await screen.findByRole('heading', { name: 'Laboratorija za proveru rutiranja' })
})

it('keeps restart disabled and does not redirect after navigating away during MFA verification', async () => {
  let resolveVerification: (response: Response) => void = () => {}
  const verification = new Promise<Response>(resolve => { resolveVerification = resolve })
  server(false, {
    mfaRequired: true,
    verificationResponse: () => verification
  })
  openPage('/login')
  await screen.findByLabelText('Password:')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))
  await screen.findByLabelText('Authenticator code digit 1 of 6')
  fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
  fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))
  await waitFor(() => {
    expect((screen.getByRole('button', { name: 'Start sign-in again' }) as HTMLButtonElement).disabled).toBe(true)
  })

  fireEvent.click(screen.getByRole('button', { name: 'Go home' }))
  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe('/')
  fireEvent.click(screen.getByRole('button', { name: 'Go to login' }))
  expect((screen.getByRole('button', { name: 'Start sign-in again' }) as HTMLButtonElement).disabled).toBe(true)

  await act(async () => resolveVerification(new Response(null, { status: 200 })))
  await waitFor(() => expect(screen.getByLabelText('Trenutna putanja').textContent).toBe('/access-demo'))
  expect(screen.queryByLabelText('Authenticator code digit 1 of 6')).toBeNull()
  expect(screen.queryByLabelText('Password:')).toBeNull()
  expect(screen.getByRole('heading', { name: 'Security Lab' })).not.toBeNull()
})

it('does not navigate away from home when MFA verification succeeds after leaving login', async () => {
  let resolveVerification: (response: Response) => void = () => {}
  const verification = new Promise<Response>(resolve => { resolveVerification = resolve })
  server(false, {
    mfaRequired: true,
    verificationResponse: () => verification
  })
  openPage('/login')
  await screen.findByLabelText('Password:')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))
  await screen.findByLabelText('Authenticator code digit 1 of 6')
  fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
  fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))
  fireEvent.click(screen.getByRole('button', { name: 'Go home' }))
  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe('/')

  await act(async () => resolveVerification(new Response(null, { status: 200 })))
  expect(screen.getByLabelText('Trenutna putanja').textContent).toBe('/')
  expect(screen.queryByLabelText('Password:')).toBeNull()
})

it('shows a session-refresh failure after returning to login', async () => {
  let resolveSessionRefresh: (response: Response) => void = () => {}
  const sessionRefresh = new Promise<Response>(resolve => { resolveSessionRefresh = resolve })
  const fetchMock = server(false, {
    mfaRequired: true,
    sessionRefreshResponse: () => sessionRefresh
  })
  openPage('/login')
  await screen.findByLabelText('Password:')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))
  await screen.findByLabelText('Authenticator code digit 1 of 6')
  fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
  fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))
  await waitFor(() => {
    expect(fetchMock.mock.calls.filter(([url]) => String(url) === '/api/auth/me')).toHaveLength(2)
  })
  fireEvent.click(screen.getByRole('button', { name: 'Go home' }))
  await act(async () => resolveSessionRefresh(new Response(null, { status: 503 })))
  fireEvent.click(screen.getByRole('button', { name: 'Go to login' }))

  expect(await screen.findByLabelText('Password:')).not.toBeNull()
  expect(screen.getByRole('alert').textContent).toContain('session could not be verified')
})
it('keeps MFA inputs disabled across navigation and shows a delayed invalid-code response', async () => {
  let resolveVerification: (response: Response) => void = () => {}
  const verification = new Promise<Response>(resolve => { resolveVerification = resolve })
  const fetchMock = server(false, {
    mfaRequired: true,
    verificationResponse: () => verification
  })
  openPage('/login')
  await screen.findByLabelText('Password:')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))
  await screen.findByLabelText('Authenticator code digit 1 of 6')
  fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
  fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))

  fireEvent.click(screen.getByRole('button', { name: 'Go home' }))
  fireEvent.click(screen.getByRole('button', { name: 'Go to login' }))
  const firstDigit = await screen.findByLabelText('Authenticator code digit 1 of 6') as HTMLInputElement
  const verifyButton = screen.getByRole('button', { name: 'Verifying…' }) as HTMLButtonElement
  expect(firstDigit.disabled).toBe(true)
  expect(verifyButton.disabled).toBe(true)
  fireEvent.submit(verifyButton.closest('form')!)
  expect(fetchMock.mock.calls.filter(([url]) => String(url) === '/api/auth/mfa/verify')).toHaveLength(1)

  await act(async () => resolveVerification(new Response(JSON.stringify({ code: 'invalid_mfa' }), { status: 401 })))
  expect((await screen.findByRole('alert')).textContent).toContain('code was not accepted')
  expect(screen.getAllByRole('textbox', { name: /Authenticator code digit/ })
    .map(element => (element as HTMLInputElement).value).join('')).toBe('')
  await waitFor(() => expect(document.activeElement).toBe(firstDigit))
  expect((screen.getByRole('button', { name: 'Verify code' }) as HTMLButtonElement).disabled).toBe(true)
})

it('returns to password sign-in when verification reports an expired session', async () => {
  server(false, {
    mfaRequired: true,
    verificationResponse: () => new Response(JSON.stringify({ code: 'session_invalid' }), { status: 401 })
  })
  openPage('/login')
  await screen.findByLabelText('Password:')
  fireEvent.change(screen.getByLabelText('E-mail:'), { target: { value: 'instructor@example.test' } })
  fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'test-password' } })
  fireEvent.click(screen.getByRole('button', { name: 'Log in' }))
  await screen.findByLabelText('Authenticator code digit 1 of 6')
  fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
  fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))

  await screen.findByLabelText('Password:')
  expect(screen.getByRole('alert').textContent).toContain('sign-in has expired')
})
