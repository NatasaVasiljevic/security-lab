import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { useState } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { AuthProvider } from '../auth/AuthContext'
import LoginPage from './page'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('LoginPage MFA transition', () => {
  it('displays the MFA step instead of the password form when MFA is pending', () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 401 })))
    render(<AuthProvider>
      <LoginPage
        mfaPending
        mfaEnrollmentRequired={false}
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
    </AuthProvider>)

    expect(screen.getByRole('group', { name: 'Additional verification required' })).not.toBeNull()
    expect(screen.getByRole('status').textContent).toContain('Enter the code from your authenticator app')
    const firstDigit = screen.getByLabelText('Authenticator code digit 1 of 6')
    expect(firstDigit).not.toBeNull()
    expect(document.activeElement).toBe(firstDigit)
    expect(screen.queryByLabelText('Password:')).toBeNull()
  })

  it('clears an existing sign-in error when an MFA attempt starts', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify({ code: 'mfa_unavailable' }), { status: 503 })))
    function LoginPageWithError() {
      const [signInError, setSignInError] = useState('Stale sign-in error')
      const [mfaError, setMfaError] = useState('')
      return <LoginPage
        mfaPending
        mfaEnrollmentRequired={false}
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

    render(<AuthProvider><LoginPageWithError /></AuthProvider>)
    fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))

    expect((await screen.findByRole('alert')).textContent).toContain('temporarily unavailable')
    expect(screen.queryByText('Stale sign-in error')).toBeNull()
  })

  it('moves focus to the required-enrollment notice when it replaces the login form', () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 401 })))
    const props = {
      mfaPending: false,
      mfaEnrollmentRequired: false,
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
    expect(screen.getByRole('status').textContent).toContain('not available yet')
    expect(screen.queryByLabelText('Authenticator code digit 1 of 6')).toBeNull()
    expect(screen.queryByLabelText('Password:')).toBeNull()
  })

  it('renders sign-in errors as text rather than HTML', () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 401 })))
    render(<MemoryRouter><AuthProvider>
      <LoginPage
        mfaPending={false}
        mfaEnrollmentRequired={false}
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
