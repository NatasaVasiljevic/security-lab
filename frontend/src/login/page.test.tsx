import { cleanup, render, screen } from '@testing-library/react'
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
        restartError=""
        onLoginAttempt={vi.fn()}
        onMfaAttempt={vi.fn()}
        onSessionExpired={vi.fn()}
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

  it('explains required MFA enrollment instead of asking for a code', () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 401 })))
    render(<AuthProvider>
      <LoginPage
        mfaPending={false}
        mfaEnrollmentRequired
        onRestart={vi.fn()}
        restarting={false}
        restartError=""
        onLoginAttempt={vi.fn()}
        onMfaAttempt={vi.fn()}
        onSessionExpired={vi.fn()}
        onMfaSuccess={async () => {}}
        onMfaRequired={vi.fn()}
        onMfaEnrollmentRequired={vi.fn()}
        onSuccess={() => true}
      />
    </AuthProvider>)

    expect(screen.getByRole('heading', { name: 'MFA setup required' })).not.toBeNull()
    expect(screen.getByRole('status').textContent).toContain('contact your administrator')
    expect(screen.queryByLabelText('Authenticator code digit 1 of 6')).toBeNull()
  })
})
