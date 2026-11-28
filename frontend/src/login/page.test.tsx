import { render, screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import LoginPage from './page'

describe('LoginPage MFA transition', () => {
  it('displays the MFA step instead of the password form when MFA is pending', () => {
    render(<LoginPage
      mfaPending
      onMfaRequired={vi.fn()}
      onSuccess={() => true}
    />)

    expect(screen.getByRole('status').textContent).toContain('Enter the code from your authenticator app')
    expect(screen.queryByLabelText('Password:')).toBeNull()
  })
})
