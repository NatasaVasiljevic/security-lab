import { SubmitEvent, type ClipboardEvent as ReactClipboardEvent, useRef, useState } from 'react'
import { useAuth } from '../auth/AuthContext'

type Props = {
  onSuccess: () => boolean
}

const INVALID_CODE_ERROR = 'The code could not be verified. Your sign-in may have expired or reached its attempt limit. Start sign-in again; if attempts are locked, wait before retrying.'
const UNAVAILABLE_ERROR = 'MFA verification is temporarily unavailable. Please try again.'
const REQUEST_ERROR = 'MFA verification could not be completed. Please try again.'

export default function MfaVerificationForm({ onSuccess }: Props) {
  const { request } = useAuth()
  const [digits, setDigits] = useState<string[]>(Array(6).fill(''))
  const [error, setError] = useState('')
  const [clipboardInvalid, setClipboardInvalid] = useState(false)
  const [loading, setLoading] = useState(false)
  const inFlight = useRef(false)
  const inputRefs = useRef<Array<HTMLInputElement | null>>([])
  const code = digits.join('')
  const codeComplete = digits.every(digit => /^\d$/.test(digit))

  const fillCode = (value: string) => {
    const pastedDigits = value.replace(/\D/g, '')
    if (pastedDigits.length !== 6) return false

    setDigits(pastedDigits.split(''))
    setError('')
    inputRefs.current[5]?.focus()
    return true
  }

  const handleDigitChange = (value: string, index: number) => {
    const entered = value.replace(/\D/g, '')
    if (entered.length > 1) {
      fillCode(entered)
      return
    }

    const wasFilled = digits[index] !== ''
    setDigits(previous => {
      const next = [...previous]
      next[index] = entered
      return next
    })
    setError('')
    setClipboardInvalid(false)
    if (entered && index < 5) inputRefs.current[index + 1]?.focus()
    else if (!entered && wasFilled && index > 0) inputRefs.current[index - 1]?.focus()
  }

  const handlePaste = (event: ReactClipboardEvent<HTMLInputElement>) => {
    const pasted = event.clipboardData.getData('text')
    event.preventDefault()
    if (fillCode(pasted)) setClipboardInvalid(false)
  }

  const handleClipboardPaste = async () => {
    if (!navigator.clipboard?.readText) {
      setError('Clipboard access is unavailable. Paste the code into a digit field instead.')
      return
    }

    try {
      const clipboardText = await navigator.clipboard.readText()
      setClipboardInvalid(!fillCode(clipboardText))
    } catch {
      setError('Clipboard access was denied. Paste the code into a digit field instead.')
    }
  }

  const handleSubmit = async (event: SubmitEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (inFlight.current || !codeComplete) return

    inFlight.current = true
    setLoading(true)
    setError('')

    let response: Response
    try {
      response = await request('/api/auth/mfa/verify', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ code })
      })
    } catch {
      inFlight.current = false
      setLoading(false)
      setError(REQUEST_ERROR)
      return
    }

    inFlight.current = false
    setLoading(false)

    if (response.ok) {
      setDigits(Array(6).fill(''))
      onSuccess()
    } else if (response.status === 401) {
      setError(INVALID_CODE_ERROR)
    } else if (response.status >= 500) {
      setError(UNAVAILABLE_ERROR)
    } else {
      setError(REQUEST_ERROR)
    }
  }

  return <form className="login-form" onSubmit={handleSubmit}>
    <div className="login-field">
      <span id="mfa-code-label">Authenticator code:</span>
      <div className="mfa-code-inputs" role="group" aria-labelledby="mfa-code-label" aria-describedby={error ? 'mfa-code-error' : undefined}>
        {Array.from({ length: 6 }, (_, index) => (
          <input
            key={index}
            ref={element => { inputRefs.current[index] = element }}
            type="text"
            inputMode="numeric"
            autoComplete={index === 0 ? 'one-time-code' : 'off'}
            pattern="[0-9]"
            maxLength={index === 0 ? 6 : 1}
            required
            autoFocus={index === 0}
            aria-label={`Authenticator code digit ${index + 1} of 6`}
            aria-invalid={error !== '' || undefined}
            value={digits[index]}
            onChange={event => handleDigitChange(event.target.value, index)}
            onPaste={handlePaste}
            onKeyDown={event => {
              if (event.key === 'Backspace' && index > 0) {
                event.preventDefault()
                if (digits[index]) {
                  setDigits(previous => {
                    const next = [...previous]
                    next[index] = ''
                    return next
                  })
                  setError('')
                }
                inputRefs.current[index - 1]?.focus()
              } else if (event.key === 'ArrowLeft' && index > 0) {
                inputRefs.current[index - 1]?.focus()
              } else if (event.key === 'ArrowRight' && index < 5) {
                inputRefs.current[index + 1]?.focus()
              }
            }}
          />
        ))}
      </div>
      <button
        type="button"
        className={`mfa-clipboard-button secondary${clipboardInvalid ? ' clipboard-invalid' : ''}`}
        aria-label={clipboardInvalid ? 'Clipboard does not contain a six-digit code. Click to check again.' : undefined}
        disabled={loading}
        onClick={() => void handleClipboardPaste()}
      >
        Paste code from clipboard
      </button>
    </div>

    {error && <p id="mfa-code-error" className="login-error" role="alert">{error}</p>}

    <button type="submit" disabled={loading || !codeComplete}>
      {loading ? 'Verifying…' : 'Verify code'}
    </button>
  </form>
}
