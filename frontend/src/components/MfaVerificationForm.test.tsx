import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { AuthProvider } from '../auth/AuthContext'
import MfaVerificationForm from './MfaVerificationForm'

const originalClipboard = navigator.clipboard

function setup(response: () => Response | Promise<Response>) {
  const fetchMock = vi.fn(async (input: RequestInfo | URL, _init?: RequestInit) => {
    const url = String(input)
    if (url === '/api/auth/me') return new Response(null, { status: 401 })
    if (url === '/api/auth/mfa/verify') return response()
    expect.fail(`Unexpected request: ${url}`)
  })
  vi.stubGlobal('fetch', fetchMock)
  const onSuccess = vi.fn(async () => {})
  const onAttempt = vi.fn()
  const onSessionExpired = vi.fn()
  const onVerifyingChange = vi.fn()
  let updateParentVerifying: (value: boolean) => void = () => {}
  function MfaFormHarness() {
    const [error, setError] = useState('')
    const [verifying, setVerifying] = useState(false)
    updateParentVerifying = setVerifying
    return <MfaVerificationForm
      onSuccess={onSuccess}
      onAttempt={onAttempt}
      onSessionExpired={onSessionExpired}
      onVerifyingChange={value => {
        onVerifyingChange(value)
        setVerifying(value)
      }}
      error={error}
      onErrorChange={setError}
      verifying={verifying}
    />
  }
  render(<AuthProvider><MfaFormHarness /></AuthProvider>)
  return {
    fetchMock,
    onSuccess,
    onAttempt,
    onSessionExpired,
    onVerifyingChange,
    setParentVerifying: (value: boolean) => act(() => updateParentVerifying(value))
  }
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  Object.defineProperty(navigator, 'clipboard', { configurable: true, value: originalClipboard })
})

it('clears the first digit on Backspace without moving focus', async () => {
  setup(() => new Response(null, { status: 200 }))
  await act(async () => {})
  const firstDigit = screen.getByLabelText('Authenticator code digit 1 of 6') as HTMLInputElement
  fireEvent.change(firstDigit, { target: { value: '1' } })
  firstDigit.focus()
  fireEvent.keyDown(firstDigit, { key: 'Backspace' })

  expect(firstDigit.value).toBe('')
  expect(document.activeElement).toBe(firstDigit)
})

it.each([
  ['Control', { ctrlKey: true }],
  ['Meta', { metaKey: true }],
  ['Alt', { altKey: true }]
])('does not handle digit input with %s held', async (_modifier, modifiers) => {
  setup(() => new Response(null, { status: 200 }))
  await act(async () => {})
  const firstDigit = screen.getByLabelText('Authenticator code digit 1 of 6') as HTMLInputElement
  firstDigit.focus()
  fireEvent.keyDown(firstDigit, { key: '1', ...modifiers })

  expect(firstDigit.value).toBe('')
  expect(document.activeElement).toBe(firstDigit)
})

describe('MfaVerificationForm', () => {
  it('submits a six-digit code to the MFA endpoint and completes login on success', async () => {
    const { fetchMock, onSuccess } = setup(() => new Response(null, { status: 200 }))
    await act(async () => {})

    const input = screen.getByLabelText('Authenticator code digit 1 of 6')
    expect(screen.getByRole('group', { name: 'Authenticator code:' })).not.toBeNull()
    expect(input.getAttribute('inputmode')).toBe('numeric')
    expect(input.getAttribute('autocomplete')).toBe('one-time-code')
    expect((screen.getByRole('button', { name: 'Verify code' }) as HTMLButtonElement).disabled).toBe(true)

    fireEvent.change(input, { target: { value: '123456' } })
    expect(screen.getAllByRole('textbox', { name: /Authenticator code digit/ }).map(element => (element as HTMLInputElement).value).join('')).toBe('123456')
    fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))

    await act(async () => {})
    expect(onSuccess).toHaveBeenCalledOnce()
    const verifyCall = fetchMock.mock.calls.find(([url]) => String(url) === '/api/auth/mfa/verify')
    expect(verifyCall?.[1]?.method).toBe('POST')
    expect(JSON.parse(String(verifyCall?.[1]?.body))).toEqual({ code: '123456' })
  })

  it('uses the latest result when clipboard reads overlap', async () => {
    const resolvers: Array<(value: string) => void> = []
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { readText: () => new Promise<string>(resolve => { resolvers.push(resolve) }) }
    })
    setup(() => new Response(null, { status: 200 }))
    await act(async () => {})

    const pasteButton = screen.getByRole('button', { name: 'Paste code from clipboard' })
    fireEvent.click(pasteButton)
    fireEvent.click(pasteButton)
    await act(async () => resolvers[1]('654321'))
    await act(async () => resolvers[0]('123456'))

    expect(screen.getAllByRole('textbox', { name: /Authenticator code digit/ })
      .map(element => (element as HTMLInputElement).value).join('')).toBe('654321')
  })

  it('distributes a keyboard paste across the six fields', async () => {
    setup(() => new Response(null, { status: 200 }))
    await act(async () => {})

    fireEvent.paste(screen.getByLabelText('Authenticator code digit 1 of 6'), {
      clipboardData: { getData: () => '12-34 56' }
    })

    await waitFor(() => {
      expect(screen.getAllByRole('textbox', { name: /Authenticator code digit/ })
        .map(element => (element as HTMLInputElement).value).join('')).toBe('123456')
    })
  })

  it('reads the clipboard only after clicking the paste button', async () => {
    const readText = vi.fn().mockResolvedValue('45 67 89')
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { readText }
    })
    setup(() => new Response(null, { status: 200 }))
    await act(async () => {})

    expect(readText).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: 'Paste code from clipboard' }))
    await waitFor(() => {
      expect(readText).toHaveBeenCalledOnce()
      expect(screen.getAllByRole('textbox', { name: /Authenticator code digit/ })
        .map(element => (element as HTMLInputElement).value).join('')).toBe('456789')
    })
  })

  it.each(['12345', '1234567'])('marks a clipboard value with a non-six-digit code as invalid: %s', async clipboardText => {
    const readText = vi.fn().mockResolvedValue(clipboardText)
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { readText }
    })
    setup(() => new Response(null, { status: 200 }))
    await act(async () => {})

    fireEvent.click(screen.getByRole('button', { name: 'Paste code from clipboard' }))
    const pasteButton = await screen.findByRole('button', {
      name: 'Clipboard does not contain a six-digit code. Click to check again.'
    })
    expect(pasteButton.classList.contains('clipboard-invalid')).toBe(true)
    expect(screen.queryByRole('alert')).toBeNull()
    expect(screen.getAllByRole('textbox', { name: /Authenticator code digit/ })
      .map(element => (element as HTMLInputElement).value).join('')).toBe('')
  })

  it('allows checking the clipboard again after an invalid value', async () => {
    const readText = vi.fn()
      .mockResolvedValueOnce('12345')
      .mockResolvedValueOnce('123456')
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { readText }
    })
    setup(() => new Response(null, { status: 200 }))
    await act(async () => {})

    fireEvent.click(screen.getByRole('button', { name: 'Paste code from clipboard' }))
    const invalidButton = await screen.findByRole('button', {
      name: 'Clipboard does not contain a six-digit code. Click to check again.'
    })
    fireEvent.click(invalidButton)

    await waitFor(() => {
      expect(screen.getAllByRole('textbox', { name: /Authenticator code digit/ })
        .map(element => (element as HTMLInputElement).value).join('')).toBe('123456')
    })
    expect(screen.queryByRole('alert')).toBeNull()
  })

  it('does not replace manual input with a delayed clipboard result', async () => {
    let resolveClipboard: (value: string) => void = () => {}
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { readText: () => new Promise<string>(resolve => { resolveClipboard = resolve }) }
    })
    setup(() => new Response(null, { status: 200 }))
    await act(async () => {})

    fireEvent.click(screen.getByRole('button', { name: 'Paste code from clipboard' }))
    const firstDigit = screen.getByLabelText('Authenticator code digit 1 of 6')
    fireEvent.keyDown(firstDigit, { key: '9' })
    await act(async () => resolveClipboard('123456'))

    expect(screen.getAllByRole('textbox', { name: /Authenticator code digit/ })
      .map(element => (element as HTMLInputElement).value).join('')).toBe('9')
  })

  it('clears the focused digit and moves backward without losing later digits', async () => {
    setup(() => new Response(null, { status: 200 }))
    await act(async () => {})
    const inputs = screen.getAllByRole('textbox', { name: /Authenticator code digit/ }) as HTMLInputElement[]

    fireEvent.paste(inputs[0], { clipboardData: { getData: () => '123456' } })
    await waitFor(() => expect(inputs.map(input => input.value).join('')).toBe('123456'))

    inputs[3].focus()
    fireEvent.keyDown(inputs[3], { key: 'Backspace' })
    expect(inputs[3].value).toBe('')
    expect(document.activeElement).toBe(inputs[2])

    fireEvent.keyDown(inputs[2], { key: 'Backspace' })
    expect(inputs[2].value).toBe('')
    expect(document.activeElement).toBe(inputs[1])

    inputs[5].focus()
    fireEvent.keyDown(inputs[5], { key: 'Backspace' })
    expect(inputs[5].value).toBe('')
    expect(document.activeElement).toBe(inputs[4])
  })

  it('moves focus backward when a digit is cleared by an input event', async () => {
    setup(() => new Response(null, { status: 200 }))
    await act(async () => {})
    const inputs = screen.getAllByRole('textbox', { name: /Authenticator code digit/ }) as HTMLInputElement[]
    fireEvent.paste(inputs[0], { clipboardData: { getData: () => '123456' } })
    await waitFor(() => expect(inputs.map(input => input.value).join('')).toBe('123456'))

    inputs[3].focus()
    fireEvent.change(inputs[3], { target: { value: '' } })

    expect(document.activeElement).toBe(inputs[2])
    expect(inputs[5].value).toBe('6')
  })

  it('reports clipboard access denial and still permits manual input', async () => {
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { readText: vi.fn().mockRejectedValue(new Error('permission denied')) }
    })
    setup(() => new Response(null, { status: 200 }))
    await act(async () => {})
    fireEvent.click(screen.getByRole('button', { name: 'Paste code from clipboard' }))

    expect((await screen.findByRole('alert')).textContent).toContain('Paste the code into a digit field')
    expect(screen.getByLabelText('Authenticator code digit 1 of 6')).not.toBeNull()
  })

  it('reports when clipboard access is unavailable and still permits manual input', async () => {
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: undefined })
    setup(() => new Response(null, { status: 200 }))
    await act(async () => {})
    fireEvent.click(screen.getByRole('button', { name: 'Paste code from clipboard' }))

    expect((await screen.findByRole('alert')).textContent).toContain('Clipboard access is unavailable')
    expect(screen.getByLabelText('Authenticator code digit 1 of 6')).not.toBeNull()
  })

  it('clears the rejected code and focuses the first field after an invalid-code 401', async () => {
    let attempts = 0
    const { fetchMock, onSuccess, onVerifyingChange } = setup(() => {
      attempts += 1
      return attempts === 1
        ? new Response(JSON.stringify({ code: 'invalid_mfa' }), { status: 401 })
        : new Response(null, { status: 200 })
    })
    await act(async () => {})
    const firstDigit = screen.getByLabelText('Authenticator code digit 1 of 6') as HTMLInputElement
    fireEvent.change(firstDigit, { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))

    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toContain('code was not accepted')
    expect(alert.textContent).toContain('wait for the lockout to expire, then start sign-in again')
    expect(screen.getAllByRole('textbox', { name: /Authenticator code digit/ })
      .map(element => (element as HTMLInputElement).value).join('')).toBe('')
    await waitFor(() => expect(document.activeElement).toBe(firstDigit))
    await waitFor(() => expect(onVerifyingChange).toHaveBeenLastCalledWith(false))

    fireEvent.change(firstDigit, { target: { value: '987654' } })
    fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))
    await waitFor(() => expect(onSuccess).toHaveBeenCalledOnce())
    expect(fetchMock.mock.calls.filter(([url]) => String(url) === '/api/auth/mfa/verify')).toHaveLength(2)
  })

  it('returns to password sign-in when the pending session is no longer valid', async () => {
    const { onSessionExpired, onSuccess } = setup(() =>
      new Response(JSON.stringify({ code: 'session_invalid' }), { status: 401 }))
    await act(async () => {})
    fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))

    await waitFor(() => expect(onSessionExpired).toHaveBeenCalledOnce())
    expect(onSuccess).not.toHaveBeenCalled()
  })

  it('shows a CSRF-specific error for a 403 response', async () => {
    setup(() => new Response(JSON.stringify({ code: 'csrf_invalid' }), { status: 403 }))
    await act(async () => {})
    fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))

    expect((await screen.findByRole('alert')).textContent).toContain('Security check failed')
  })

  it('shows a useful error when the verification request has a network failure', async () => {
    setup(() => Promise.reject(new TypeError('network failure')))
    await act(async () => {})
    fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))

    expect((await screen.findByRole('alert')).textContent).toContain('could not be completed')
  })

  it.each([
    ['403', () => new Response(JSON.stringify({ code: 'csrf_invalid' }), { status: 403 })],
    ['network failure', () => Promise.reject(new TypeError('network failure'))],
    ['400', () => new Response(JSON.stringify({ code: 'invalid_request' }), { status: 400 })]
  ])('clears all digits and restores focus after a %s', async (_failure, response) => {
    setup(response)
    await act(async () => {})
    const inputs = screen.getAllByRole('textbox', { name: /Authenticator code digit/ }) as HTMLInputElement[]
    fireEvent.paste(inputs[0], { clipboardData: { getData: () => '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))

    await screen.findByRole('alert')
    expect(inputs.map(input => input.value).join('')).toBe('')
    await waitFor(() => expect(document.activeElement).toBe(inputs[0]))
  })

  it('guards form submission when the shared verification state is already active', async () => {
    const { fetchMock, setParentVerifying } = setup(() => new Response(null, { status: 200 }))
    await act(async () => {})
    const firstDigit = screen.getByLabelText('Authenticator code digit 1 of 6')
    fireEvent.change(firstDigit, { target: { value: '123456' } })
    setParentVerifying(true)

    fireEvent.submit(screen.getByRole('button', { name: 'Verifying…' }).closest('form')!)
    expect(fetchMock.mock.calls.filter(([url]) => String(url) === '/api/auth/mfa/verify')).toHaveLength(0)
  })

  it('lets the user replace a code after a server error, including repeating the same digit', async () => {
    const { fetchMock } = setup(() => new Response(JSON.stringify({ code: 'mfa_unavailable' }), { status: 503 }))
    await act(async () => {})
    const inputs = screen.getAllByRole('textbox', { name: /Authenticator code digit/ }) as HTMLInputElement[]
    fireEvent.paste(inputs[0], { clipboardData: { getData: () => '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))
    expect((await screen.findByRole('alert')).textContent).toContain('temporarily unavailable')
    expect(inputs.map(input => input.value).join('')).toBe('')
    await waitFor(() => expect(document.activeElement).toBe(inputs[0]))

    for (const [index, digit] of Array.from('187654').entries()) {
      fireEvent.keyDown(inputs[index], { key: digit })
    }

    expect(inputs.map(input => input.value).join('')).toBe('187654')
    fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))
    await waitFor(() => {
      const verifyCalls = fetchMock.mock.calls.filter(([url]) => String(url) === '/api/auth/mfa/verify')
      expect(verifyCalls).toHaveLength(2)
      expect(JSON.parse(String(verifyCalls[1][1]?.body))).toEqual({ code: '187654' })
    })
  })

  it('selects an existing digit when its field receives focus', async () => {
    setup(() => new Response(null, { status: 200 }))
    await act(async () => {})
    const input = screen.getByLabelText('Authenticator code digit 1 of 6') as HTMLInputElement
    fireEvent.change(input, { target: { value: '1' } })
    input.focus()

    expect(input.selectionStart).toBe(0)
    expect(input.selectionEnd).toBe(1)
  })

  it('does not submit a second verification while the first is in flight', async () => {
    let resolveResponse: (response: Response) => void = () => {}
    const pendingResponse = new Promise<Response>(resolve => { resolveResponse = resolve })
    const { fetchMock } = setup(() => pendingResponse)
    await act(async () => {})
    fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
    const form = screen.getByRole('button', { name: 'Verify code' }).closest('form')!
    fireEvent.submit(form)
    fireEvent.submit(form)

    await waitFor(() => {
      expect(fetchMock.mock.calls.filter(([url]) => String(url) === '/api/auth/mfa/verify')).toHaveLength(1)
    })
    expect((screen.getByLabelText('Authenticator code digit 1 of 6') as HTMLInputElement).disabled).toBe(true)
    resolveResponse(new Response(JSON.stringify({ code: 'mfa_unavailable' }), { status: 503 }))
    expect((await screen.findByRole('alert')).textContent).toContain('temporarily unavailable')
  })

  it('announces an incomplete keyboard paste visibly', async () => {
    const { fetchMock, onSuccess } = setup(() => new Response(null, { status: 200 }))
    await act(async () => {})
    fireEvent.paste(screen.getByLabelText('Authenticator code digit 1 of 6'), {
      clipboardData: { getData: () => '12345' }
    })

    expect((await screen.findByRole('status')).textContent).toContain('exactly six digits')
    expect(onSuccess).not.toHaveBeenCalled()
    expect(fetchMock.mock.calls.some(([url]) => String(url) === '/api/auth/mfa/verify')).toBe(false)
  })

  it('shows a temporary-service message for server errors', async () => {
    setup(() => new Response(JSON.stringify({ code: 'mfa_unavailable' }), { status: 503 }))
    await act(async () => {})
    fireEvent.change(screen.getByLabelText('Authenticator code digit 1 of 6'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: 'Verify code' }))

    expect((await screen.findByRole('alert')).textContent).toContain('temporarily unavailable')
  })
})
