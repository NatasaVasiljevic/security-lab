import { cleanup, fireEvent, render, screen } from '@testing-library/react'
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

    expect(screen.getByRole('status').textContent).toContain('Enter the code from your authenticator app')
    expect(screen.getByLabelText('Authenticator code digit 1 of 6')).not.toBeNull()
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

  it('explains required MFA enrollment instead of asking for a code', () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 401 })))
    render(<AuthProvider>
      <LoginPage
        mfaPending={false}
        mfaEnrollmentRequired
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

    expect(screen.getByRole('heading', { name: 'MFA setup required' })).not.toBeNull()
    expect(screen.getByRole('group', { name: 'MFA setup required' })).not.toBeNull()
    expect(screen.getByRole('status').textContent).toContain('not available yet')
    expect(screen.queryByLabelText('Authenticator code digit 1 of 6')).toBeNull()
  })
})
