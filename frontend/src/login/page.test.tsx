import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { MemoryRouter, useLocation, useNavigationType } from 'react-router-dom'
import { useState } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { AuthProvider } from '../auth/AuthContext'
import { MFA_MESSAGES } from '../components/mfa/mfaMessages'
import { OIDC_FAILED_MESSAGE } from '../components/OidcLogin'
import LoginPage from './page'

const START = '/api/auth/mfa/enroll/required'
const CONFIRM = '/api/auth/mfa/enroll/required/confirm'
const VERIFY = '/api/auth/mfa/verify'
const URI = 'otpauth://totp/Security%20Lab:a%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=Security%20Lab'
const SECRET = 'JBSWY3DPEHPK3PXP'
const KEY = 'JBSW Y3DP EHPK 3PXP'
const json = (status: number, body: object = {}) => new Response(JSON.stringify(body), { status })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  localStorage.clear()
  sessionStorage.clear()
})

function fakeApi(confirmResponse = json(200), startResponse = json(200, { uri: URI }), verifyResponse = json(200)) {
  const fetchMock = vi.fn(async (input: RequestInfo | URL, _init?: RequestInit) => {
    const path = String(input)
    if (path === '/api/auth/me') return json(401, { code: 'session_invalid' })
    if (path === '/api/auth/csrf') return json(200, { token: 'csrf-token' })
    if (path === '/api/auth/login') return json(200, { userId: 'user-id', mfaRequired: false, mfaEnrollmentRequired: true })
    if (path === START) return startResponse
    if (path === CONFIRM) return confirmResponse
    if (path === VERIFY) return verifyResponse
    return json(404)
  })
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

type FlowStep = 'enrollment' | 'verification' | 'credentials'

function RequiredEnrollmentFlow({
  initialStep = 'enrollment',
  onMfaSuccess = async () => {}
}: { initialStep?: FlowStep; onMfaSuccess?: () => Promise<void> }) {
  const [step, setStep] = useState<FlowStep>(initialStep)
  const [enrolled, setEnrolled] = useState(false)
  const [signInError, setSignInError] = useState('')

  return <LoginPage
    mfaPending={step === 'verification'}
    mfaEnrollmentRequired={step === 'enrollment'}
    mfaEnrolled={enrolled}
    onRestart={() => setStep('credentials')}
    restarting={false}
    signInError={signInError}
    onLoginAttempt={vi.fn()}
    onMfaAttempt={vi.fn()}
    onSessionExpired={() => {
      setStep('credentials')
      setSignInError('Your sign-in has expired. Please sign in again.')
    }}
    verifying={false}
    onVerifyingChange={vi.fn()}
    mfaError=""
    onMfaErrorChange={vi.fn()}
    onMfaSuccess={onMfaSuccess}
    onMfaRequired={(wasEnrolled = false) => {
      setStep('verification')
      setEnrolled(wasEnrolled)
    }}
    onMfaEnrollmentRequired={() => {
      setStep('enrollment')
      setEnrolled(false)
    }}
    onSuccess={() => true}
  />
}

function renderPendingEnrollment(confirmResponse = json(200)) {
  fakeApi(confirmResponse, json(409, { code: 'mfa_enrollment_pending' }))
  return render(<MemoryRouter><AuthProvider><RequiredEnrollmentFlow /></AuthProvider></MemoryRouter>)
}

async function beginPendingEnrollment() {
  fireEvent.click(await screen.findByRole('button', { name: 'Set up authenticator' }))
  expect(await screen.findByText(MFA_MESSAGES.requiredPending)).toBeTruthy()
}

describe('LoginPage MFA transition', () => {
  it('displays the MFA step instead of the password form when MFA is pending', () => {
    vi.stubGlobal('fetch', vi.fn(async () => json(401, { code: 'session_invalid' })))
    render(<MemoryRouter><AuthProvider>
      <LoginPage
        mfaPending
        mfaEnrollmentRequired={false}
        mfaEnrolled={false}
        onRestart={vi.fn()}
        restarting={false}
        signInError=""
        onLoginAttempt={vi.fn()}
        onMfaAttempt={vi.fn()}
        onSessionExpired={vi.fn()}
        verifying={false}
        onVerifyingChange={vi.fn()}
        mfaError=""
        onMfaErrorChange={vi.fn()}
        onMfaSuccess={async () => {}}
        onMfaRequired={vi.fn()}
        onMfaEnrollmentRequired={vi.fn()}
        onSuccess={() => true}
      />
    </AuthProvider></MemoryRouter>)

    expect(screen.getByRole('group', { name: 'Additional verification required' })).not.toBeNull()
    expect(screen.getByRole('status').textContent).toContain('Enter the code from your authenticator app')
    const firstDigit = screen.getByLabelText('Authenticator code digit 1 of 6')
    expect(firstDigit).not.toBeNull()
    expect(document.activeElement).toBe(firstDigit)
    expect(screen.queryByLabelText('Password:')).toBeNull()
  })

  it('clears an existing sign-in error when an MFA attempt starts', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => json(503, { code: 'mfa_unavailable' })))
    function LoginPageWithError() {
      const [signInError, setSignInError] = useState('Stale sign-in error')
      const [mfaError, setMfaError] = useState('')
      return <LoginPage
        mfaPending
        mfaEnrollmentRequired={false}
        mfaEnrolled={false}
        onRestart={vi.fn()}
        restarting={false}
        signInError={signInError}
        onLoginAttempt={vi.fn()}
        onMfaAttempt={() => setSignInError('')}
        onSessionExpired={vi.fn()}
        verifying={false}
        onVerifyingChange={vi.fn()}
        mfaError={mfaError}
        onMfaErrorChange={setMfaError}
        onMfaSuccess={async () => {}}
        onMfaRequired={vi.fn()}
        onMfaEnrollmentRequired={vi.fn()}
        onSuccess={() => true}
      />
    }

    render(<MemoryRouter><AuthProvider><LoginPageWithError /></AuthProvider></MemoryRouter>)
    fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))

    expect((await screen.findByRole('alert')).textContent).toContain('temporarily unavailable')
    expect(screen.queryByText('Stale sign-in error')).toBeNull()
  })

  it('starts required enrollment and moves to verification after confirmation', async () => {
    const fetchMock = fakeApi()
    render(<MemoryRouter><AuthProvider><RequiredEnrollmentFlow /></AuthProvider></MemoryRouter>)

    fireEvent.click(await screen.findByRole('button', { name: 'Set up authenticator' }))
    await screen.findByRole('img', { name: 'QR code for your authenticator app' })
    expect(screen.getByText(KEY)).not.toBeNull()
    expect(fetchMock.mock.calls.find(([input]) => String(input) === START)?.[1]).toMatchObject({ method: 'POST' })
    expect(fetchMock.mock.calls.find(([input]) => String(input) === START)?.[1]?.body).toBeUndefined()

    fireEvent.change(screen.getByLabelText('6-digit code'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Enable' }))

    expect(await screen.findByLabelText('Authenticator code digit 1 of 6')).not.toBeNull()
    expect(screen.getByText(MFA_MESSAGES.verificationAfterEnrollment)).not.toBeNull()
    expect(screen.queryByText(KEY)).toBeNull()
    expect(document.body.textContent).not.toContain(SECRET)
    expect(localStorage.length).toBe(0)
    expect(sessionStorage.length).toBe(0)
  })

  it('keeps the setup visible on a wrong code without checking the active-session endpoint', async () => {
    const fetchMock = fakeApi(json(401, { code: 'invalid_mfa' }))
    render(<MemoryRouter><AuthProvider><RequiredEnrollmentFlow /></AuthProvider></MemoryRouter>)
    fireEvent.click(await screen.findByRole('button', { name: 'Set up authenticator' }))
    await screen.findByText(KEY)
    fireEvent.change(screen.getByLabelText('6-digit code'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Enable' }))

    expect((await screen.findByRole('alert')).textContent).toContain(MFA_MESSAGES.requiredInvalidCode)
    expect(screen.getByText(KEY)).not.toBeNull()
    expect(screen.queryByLabelText('Authenticator code digit 1 of 6')).toBeNull()
    expect(fetchMock.mock.calls.filter(([input]) => String(input) === '/api/auth/me')).toHaveLength(1)
  })

  it('returns to credentials when the pending session has expired', async () => {
    fakeApi(json(401, { code: 'session_invalid' }))
    render(<MemoryRouter><AuthProvider><RequiredEnrollmentFlow /></AuthProvider></MemoryRouter>)
    fireEvent.click(await screen.findByRole('button', { name: 'Set up authenticator' }))
    await screen.findByText(KEY)
    fireEvent.change(screen.getByLabelText('6-digit code'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Enable' }))

    expect(await screen.findByLabelText('E-mail:')).not.toBeNull()
    expect(screen.getByRole('alert').textContent).toContain('Your sign-in has expired')
    expect(screen.queryByText(KEY)).toBeNull()
  })

  it('shows a forbidden message and stays in enrollment when the start request returns invalid_mfa', async () => {
    fakeApi(json(200), json(401, { code: 'invalid_mfa' }))
    render(<MemoryRouter><AuthProvider><RequiredEnrollmentFlow /></AuthProvider></MemoryRouter>)

    fireEvent.click(await screen.findByRole('button', { name: 'Set up authenticator' }))

    expect((await screen.findByRole('alert')).textContent).toContain(MFA_MESSAGES.forbidden)
    expect(screen.getByRole('button', { name: 'Set up authenticator' })).not.toBeNull()
    expect(screen.queryByLabelText('E-mail:')).toBeNull()
  })

  it('returns to credentials when the start request returns session_invalid', async () => {
    fakeApi(json(200), json(401, { code: 'session_invalid' }))
    render(<MemoryRouter><AuthProvider><RequiredEnrollmentFlow /></AuthProvider></MemoryRouter>)

    fireEvent.click(await screen.findByRole('button', { name: 'Set up authenticator' }))

    expect(await screen.findByLabelText('E-mail:')).not.toBeNull()
    expect(screen.getByRole('alert').textContent).toContain('Your sign-in has expired')
  })

  it('does not send duplicate required-enrollment requests on double click', async () => {
    const fetchMock = fakeApi()
    render(<MemoryRouter><AuthProvider><RequiredEnrollmentFlow /></AuthProvider></MemoryRouter>)
    const start = await screen.findByRole('button', { name: 'Set up authenticator' })

    fireEvent.click(start)
    fireEvent.click(start)

    await screen.findByText(KEY)
    expect(fetchMock.mock.calls.filter(([input]) => String(input) === START)).toHaveLength(1)
  })

  it('moves an already-enrolled account directly to MFA verification', async () => {
    fakeApi(json(200), json(409, { code: 'mfa_already_enabled' }))
    render(<MemoryRouter><AuthProvider><RequiredEnrollmentFlow /></AuthProvider></MemoryRouter>)

    fireEvent.click(await screen.findByRole('button', { name: 'Set up authenticator' }))

    expect(await screen.findByLabelText('Authenticator code digit 1 of 6')).not.toBeNull()
    expect(screen.queryByText(MFA_MESSAGES.verificationAfterEnrollment)).toBeNull()
    expect(screen.queryByRole('img', { name: 'QR code for your authenticator app' })).toBeNull()
  })

  it('starts fresh enrollment after restarting sign-in following a completed enrollment', async () => {
    fakeApi()
    render(<MemoryRouter><AuthProvider><RequiredEnrollmentFlow /></AuthProvider></MemoryRouter>)
    fireEvent.click(await screen.findByRole('button', { name: 'Set up authenticator' }))
    await screen.findByText(KEY)
    fireEvent.change(screen.getByLabelText('6-digit code'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Enable' }))
    await screen.findByLabelText('Authenticator code digit 1 of 6')

    fireEvent.click(screen.getByRole('button', { name: 'Start sign-in again' }))
    fireEvent.change(await screen.findByLabelText('E-mail:'), { target: { value: 'admin@example.com' } })
    fireEvent.change(screen.getByLabelText('Password:'), { target: { value: 'password' } })
    fireEvent.click(screen.getByRole('button', { name: 'Log in' }))

    expect(await screen.findByRole('button', { name: 'Set up authenticator' })).not.toBeNull()
  })

  it('shows a clear restart message when the server has a pending enrollment', async () => {
    renderPendingEnrollment()
    await beginPendingEnrollment()
    expect(screen.getByLabelText('6-digit code')).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Start sign-in again' })).not.toBeNull()
  })

  it('confirms a pending enrollment and moves to MFA verification', async () => {
    renderPendingEnrollment()
    await beginPendingEnrollment()
    fireEvent.change(screen.getByLabelText('6-digit code'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Enable' }))

    expect(await screen.findByLabelText('Authenticator code digit 1 of 6')).not.toBeNull()
    expect(screen.getByText(MFA_MESSAGES.verificationAfterEnrollment)).not.toBeNull()
    expect(screen.queryByRole('img', { name: 'QR code for your authenticator app' })).toBeNull()
  })

  it('keeps a pending enrollment screen visible after a wrong code', async () => {
    renderPendingEnrollment(json(401, { code: 'invalid_mfa' }))
    await beginPendingEnrollment()
    fireEvent.change(screen.getByLabelText('6-digit code'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Enable' }))

    expect((await screen.findByRole('alert')).textContent).toContain(MFA_MESSAGES.requiredInvalidCode)
    expect(screen.getByText(MFA_MESSAGES.requiredPending)).not.toBeNull()
    expect(screen.getByLabelText('6-digit code')).not.toBeNull()
    expect(screen.getByRole('button', { name: 'Start sign-in again' })).not.toBeNull()
  })

  it('returns to credentials when a pending enrollment confirmation session has expired', async () => {
    renderPendingEnrollment(json(401, { code: 'session_invalid' }))
    await beginPendingEnrollment()
    fireEvent.change(screen.getByLabelText('6-digit code'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Enable' }))

    expect(await screen.findByLabelText('E-mail:')).not.toBeNull()
    expect(screen.getByRole('alert').textContent).toContain('Your sign-in has expired')
    expect(screen.queryByText(MFA_MESSAGES.requiredPending)).toBeNull()
  })

  it('moves focus to the required-enrollment notice when it replaces the login form', () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 401 })))
    const props = {
      mfaPending: false,
      mfaEnrollmentRequired: false,
      mfaEnrolled: false,
      onRestart: vi.fn(),
      restarting: false,
      signInError: '',
      onLoginAttempt: vi.fn(),
      onMfaAttempt: vi.fn(),
      onSessionExpired: vi.fn(),
      verifying: false,
      onVerifyingChange: vi.fn(),
      mfaError: '',
      onMfaErrorChange: vi.fn(),
      onMfaSuccess: async () => {},
      onMfaRequired: vi.fn(),
      onMfaEnrollmentRequired: vi.fn(),
      onSuccess: () => true
    }
    const { rerender } = render(<MemoryRouter><AuthProvider><LoginPage {...props} /></AuthProvider></MemoryRouter>)
    expect(screen.getByLabelText('Password:')).not.toBeNull()

    rerender(<MemoryRouter><AuthProvider><LoginPage {...props} mfaEnrollmentRequired /></AuthProvider></MemoryRouter>)

    const heading = screen.getByRole('heading', { name: 'MFA setup required' })
    expect(screen.getByRole('group', { name: 'MFA setup required' })).not.toBeNull()
    expect(document.activeElement).toBe(heading)
    expect(screen.getByRole('status').textContent).toContain('Set up an authenticator')
    expect(screen.queryByLabelText('Authenticator code digit 1 of 6')).toBeNull()
    expect(screen.queryByLabelText('Password:')).toBeNull()
  })

  it('renders sign-in errors as text rather than HTML', () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 401 })))
    render(<MemoryRouter><AuthProvider>
      <LoginPage
        mfaPending={false}
        mfaEnrollmentRequired={false}
        mfaEnrolled={false}
        onRestart={vi.fn()}
        restarting={false}
        signInError={'<img src=x onerror="alert(1)">'}
        onLoginAttempt={vi.fn()}
        onMfaAttempt={vi.fn()}
        onSessionExpired={vi.fn()}
        verifying={false}
        onVerifyingChange={vi.fn()}
        mfaError=""
        onMfaErrorChange={vi.fn()}
        onMfaSuccess={async () => {}}
        onMfaRequired={vi.fn()}
        onMfaEnrollmentRequired={vi.fn()}
        onSuccess={() => true}
      />
    </AuthProvider></MemoryRouter>)

    expect(screen.getByRole('alert').textContent).toBe('<img src=x onerror="alert(1)">')
    expect(screen.queryByRole('img')).toBeNull()
  })
})

type Seen = { search: string; navigation: string; state: unknown }

/** Records the router location without rendering it: nothing from the URL may reach the page. */
function LocationProbe({ seen }: { seen: Seen }) {
  const location = useLocation()
  seen.search = location.search
  seen.state = location.state
  seen.navigation = useNavigationType()
  return null
}

function renderOidcRedirect(url: string, state?: unknown) {
  const seen: Seen = { search: '', navigation: '', state: undefined }
  const onMfaSuccess = vi.fn(async () => {})
  const [pathname, search = ''] = url.split('?')
  render(<MemoryRouter initialEntries={[{ pathname, search: search && `?${search}`, state }]}>
    <AuthProvider>
      <RequiredEnrollmentFlow initialStep="credentials" onMfaSuccess={onMfaSuccess} />
      <LocationProbe seen={seen} />
    </AuthProvider>
  </MemoryRouter>)
  return { seen, onMfaSuccess }
}

async function submitVerificationCode() {
  fireEvent.change(await screen.findByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
  fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))
}

const calls = (fetchMock: ReturnType<typeof fakeApi>, path: string) =>
  fetchMock.mock.calls.filter(([input]) => String(input) === path)

describe('LoginPage MFA step after an OIDC login (#435)', () => {
  it('shows code verification for ?mfa=verify and removes the parameter with replace after success', async () => {
    const fetchMock = fakeApi()
    const { seen, onMfaSuccess } = renderOidcRedirect('/login?mfa=verify', { from: '/catalog' })

    expect(await screen.findByRole('group', { name: 'Additional verification required' })).not.toBeNull()
    expect(screen.queryByLabelText('Password:')).toBeNull()
    expect(screen.queryByText(MFA_MESSAGES.verificationAfterEnrollment)).toBeNull()

    await submitVerificationCode()

    await vi.waitFor(() => expect(onMfaSuccess).toHaveBeenCalledTimes(1))
    expect(calls(fetchMock, VERIFY)).toHaveLength(1)
    await vi.waitFor(() => {
      expect(seen.search).toBe('')
      expect(seen.navigation).toBe('REPLACE')
      expect(seen.state).toEqual({ from: '/catalog' })
    })
    // Only AuthProvider's start-up check: the MFA step is never detected through /api/auth/me.
    expect(calls(fetchMock, '/api/auth/me')).toHaveLength(1)
  })

  it('runs required enrollment for ?mfa=enroll, then verification, then sign-in', async () => {
    const fetchMock = fakeApi()
    const { seen, onMfaSuccess } = renderOidcRedirect('/login?mfa=enroll')

    expect(await screen.findByRole('heading', { name: 'MFA setup required' })).not.toBeNull()
    expect(screen.queryByLabelText('Password:')).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Set up authenticator' }))
    await screen.findByText(KEY)
    fireEvent.change(screen.getByLabelText('6-digit code'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Enable' }))

    expect(await screen.findByText(MFA_MESSAGES.verificationAfterEnrollment)).not.toBeNull()
    expect(seen.search).toBe('?mfa=enroll')
    await submitVerificationCode()

    await vi.waitFor(() => expect(onMfaSuccess).toHaveBeenCalledTimes(1))
    expect(calls(fetchMock, START)).toHaveLength(1)
    expect(calls(fetchMock, CONFIRM)).toHaveLength(1)
    await vi.waitFor(() => {
      expect(seen.search).toBe('')
      expect(seen.navigation).toBe('REPLACE')
    })
    expect(document.body.textContent).not.toContain(SECRET)
  })

  it('prefers enrollment when the URL carries both values', async () => {
    fakeApi()
    renderOidcRedirect('/login?mfa=verify&mfa=enroll')

    expect(await screen.findByRole('heading', { name: 'MFA setup required' })).not.toBeNull()
    expect(screen.queryByLabelText('Authenticator code digit 1 of 6')).toBeNull()
  })

  it('returns to the password form when ?mfa=verify is forged without a MfaPending session', async () => {
    fakeApi(json(200), json(200, { uri: URI }), json(401, { code: 'session_invalid' }))
    const { seen, onMfaSuccess } = renderOidcRedirect('/login?mfa=verify')

    await submitVerificationCode()

    expect(await screen.findByLabelText('E-mail:')).not.toBeNull()
    expect(screen.getByRole('alert').textContent).toContain('Your sign-in has expired')
    expect(onMfaSuccess).not.toHaveBeenCalled()
    await vi.waitFor(() => {
      expect(seen.search).toBe('')
      expect(seen.navigation).toBe('REPLACE')
    })
    // The parameter is gone, so the MFA step does not come back.
    expect(screen.getByLabelText('E-mail:')).not.toBeNull()
    expect(screen.queryByLabelText('Authenticator code digit 1 of 6')).toBeNull()
  })

  it('returns to the password form when ?mfa=enroll is forged without a MfaPending session', async () => {
    fakeApi(json(200), json(401, { code: 'session_invalid' }))
    const { seen, onMfaSuccess } = renderOidcRedirect('/login?mfa=enroll')

    fireEvent.click(await screen.findByRole('button', { name: 'Set up authenticator' }))

    expect(await screen.findByLabelText('E-mail:')).not.toBeNull()
    expect(screen.getByRole('alert').textContent).toContain('Your sign-in has expired')
    expect(onMfaSuccess).not.toHaveBeenCalled()
    await vi.waitFor(() => {
      expect(seen.search).toBe('')
    })
  })

  it('removes ?mfa= when sign-in is restarted from the MFA step', async () => {
    fakeApi()
    const { seen } = renderOidcRedirect('/login?mfa=verify')

    fireEvent.click(await screen.findByRole('button', { name: 'Start sign-in again' }))

    expect(await screen.findByLabelText('E-mail:')).not.toBeNull()
    await vi.waitFor(() => {
      expect(seen.search).toBe('')
      expect(seen.navigation).toBe('REPLACE')
    })
  })

  it.each([
    '/login?mfa=xyz',
    '/login?mfa=',
    '/login?mfa=VERIFY',
    '/login?mfa=%3Cscript%3Ealert(1)%3C%2Fscript%3E',
  ])('ignores an unknown value and shows the password form for %s', async url => {
    const fetchMock = fakeApi()
    const { seen } = renderOidcRedirect(url)

    expect(await screen.findByLabelText('Password:')).not.toBeNull()
    expect(screen.queryByRole('group', { name: 'Additional verification required' })).toBeNull()
    expect(screen.queryByRole('heading', { name: 'MFA setup required' })).toBeNull()
    expect(document.body.textContent).not.toMatch(/xyz|script|VERIFY/)
    expect(seen.navigation).toBe('POP')
    expect(calls(fetchMock, START)).toHaveLength(0)
    expect(calls(fetchMock, VERIFY)).toHaveLength(0)
  })

  it('still shows the generic OIDC failure message for ?oidc=failed', async () => {
    fakeApi()
    renderOidcRedirect('/login?oidc=failed')

    expect((await screen.findByRole('alert')).textContent).toBe(OIDC_FAILED_MESSAGE)
    expect(screen.getByLabelText('Password:')).not.toBeNull()
  })
})
