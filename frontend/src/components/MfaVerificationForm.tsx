import { SubmitEvent, type ClipboardEvent as ReactClipboardEvent, useEffect, useRef, useState } from 'react'
import { useAuth } from '../auth/AuthContext'
import BackupCodeVerificationForm from './mfa/BackupCodeVerificationForm'

export type MfaVerificationProps = {
  onSuccess: () => Promise<void>
  onAttempt: () => void
  onSessionExpired: () => void
  onVerifyingChange: (verifying: boolean) => void
  error: string
  onErrorChange: (error: string) => void
  verifying: boolean
}

const INVALID_CODE_ERROR = 'The code was not accepted. Enter a new code. If you have reached the attempt limit, wait for the lockout to expire, then start sign-in again.'
const CSRF_ERROR = 'Security check failed. Refresh the page and try again.'
const UNAVAILABLE_ERROR = 'MFA verification is temporarily unavailable. Please try again.'
const REQUEST_ERROR = 'MFA verification could not be completed. Please try again.'

function responseCode(value: unknown): string | null {
  return typeof value === 'object'
    && value !== null
    && 'code' in value
    && typeof value.code === 'string'
    ? value.code
    : null
}

async function getResponseCode(response: Response): Promise<string | null> {
  try {
    return responseCode(await response.json())
  } catch {
    return null
  }
}

function TotpVerificationForm({
  onSuccess,
  onAttempt,
  onSessionExpired,
  onVerifyingChange,
  error,
  onErrorChange,
  verifying
}: MfaVerificationProps) {
  const { request } = useAuth()
  const [digits, setDigits] = useState<string[]>(Array(6).fill(''))
  const [clipboardInvalid, setClipboardInvalid] = useState(false)
  const [loading, setLoading] = useState(false)
  const inFlight = useRef(false)
  const inputRevision = useRef(0)
  const clipboardReadSequence = useRef(0)
  const inputRefs = useRef<Array<HTMLInputElement | null>>([])
  const code = digits.join('')
  const codeComplete = digits.every(digit => /^\d$/.test(digit))
  const disabled = loading || verifying

  useEffect(() => {
      return () => {
          clipboardReadSequence.current += 1
          inputRevision.current += 1
      }
  }, [])

  useEffect(() => {
    const requestError = [INVALID_CODE_ERROR, CSRF_ERROR, UNAVAILABLE_ERROR, REQUEST_ERROR].includes(error)
    if (!disabled && requestError) inputRefs.current[0]?.focus()
  }, [disabled, error])

  const fillCode = (value: string) => {
    const pastedDigits = value.replace(/\D/g, '')
    if (pastedDigits.length !== 6) return false

    setDigits(pastedDigits.split(''))
    onErrorChange('')
    inputRefs.current[5]?.focus()
    return true
  }

  const handleDigitChange = (value: string, index: number) => {
    inputRevision.current += 1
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
    onErrorChange('')
    setClipboardInvalid(false)
    if (entered && index < 5) inputRefs.current[index + 1]?.focus()
    else if (!entered && wasFilled && index > 0) inputRefs.current[index - 1]?.focus()
  }

  const handlePaste = (event: ReactClipboardEvent<HTMLInputElement>) => {
    inputRevision.current += 1
    const pasted = event.clipboardData.getData('text')
    event.preventDefault()
    onErrorChange('')
    if (fillCode(pasted)) setClipboardInvalid(false)
    else setClipboardInvalid(true)
  }

  const handleClipboardPaste = async () => {
    const requestSequence = ++clipboardReadSequence.current
    const revisionAtRequest = inputRevision.current
    if (!navigator.clipboard?.readText) {
      onErrorChange('Clipboard access is unavailable. Paste the code into a digit field instead.')
      return
    }

    try {
      const clipboardText = await navigator.clipboard.readText()
      if (requestSequence !== clipboardReadSequence.current || revisionAtRequest !== inputRevision.current) return
      onErrorChange('')
      setClipboardInvalid(!fillCode(clipboardText))
    } catch {
      if (requestSequence !== clipboardReadSequence.current || revisionAtRequest !== inputRevision.current) return
      onErrorChange('Clipboard access was denied. Paste the code into a digit field instead.')
    }
  }

  const handleSubmit = async (event: SubmitEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (inFlight.current || verifying || !codeComplete) return

    inFlight.current = true
    setLoading(true)
    onVerifyingChange(true)
    onErrorChange('')
    setClipboardInvalid(false)
    onAttempt()

    try {
      let response: Response
      try {
        response = await request('/api/auth/mfa/verify', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ code })
        })
      } catch {
        setDigits(Array(6).fill(''))
        onErrorChange(REQUEST_ERROR)
        return
      }

      if (response.ok) {
        setDigits(Array(6).fill(''))
        await onSuccess()
      } else if (response.status === 401) {
        const code = await getResponseCode(response)
        setDigits(Array(6).fill(''))
        if (code === 'session_invalid') {
          onErrorChange('')
          onSessionExpired()
          return
        }
        onErrorChange(INVALID_CODE_ERROR)
      } else if (response.status === 403) {
        setDigits(Array(6).fill(''))
        onErrorChange(CSRF_ERROR)
      } else if (response.status >= 500) {
        setDigits(Array(6).fill(''))
        onErrorChange(UNAVAILABLE_ERROR)
      } else {
        setDigits(Array(6).fill(''))
        onErrorChange(REQUEST_ERROR)
      }
    } finally {
      inFlight.current = false
      setLoading(false)
      onVerifyingChange(false)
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
            disabled={disabled}
            aria-label={`Authenticator code digit ${index + 1} of 6`}
            aria-invalid={error !== '' || undefined}
            value={digits[index]}
            onFocus={event => event.currentTarget.select()}
            onChange={event => handleDigitChange(event.target.value, index)}
            onPaste={handlePaste}
            onKeyDown={event => {
              if (/^\d$/.test(event.key) && !event.ctrlKey && !event.metaKey && !event.altKey && !event.repeat) {
                event.preventDefault()
                inputRevision.current += 1
                setDigits(previous => {
                  const next = [...previous]
                  next[index] = event.key
                  return next
                })
                onErrorChange('')
                setClipboardInvalid(false)
                if (index < 5) inputRefs.current[index + 1]?.focus()
              } else if (event.key === 'Backspace' && index > 0) {
                event.preventDefault()
                if (digits[index]) {
                  inputRevision.current += 1
                  setDigits(previous => {
                    const next = [...previous]
                    next[index] = ''
                    return next
                  })
                  onErrorChange('')
                }
                inputRefs.current[index - 1]?.focus()
              } else if (event.key === 'Backspace' && index === 0 && digits[index]) {
                event.preventDefault()
                inputRevision.current += 1
                setDigits(previous => {
                  const next = [...previous]
                  next[index] = ''
                  return next
                })
                onErrorChange('')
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
        disabled={disabled}
        onClick={() => void handleClipboardPaste()}
      >
        Paste code from clipboard
      </button>
      {clipboardInvalid && <p className="mfa-clipboard-feedback" role="status">
        The clipboard must contain exactly six digits.
      </p>}
    </div>

    {error && <p id="mfa-code-error" className="login-error" role="alert">{error}</p>}

    <button type="submit" disabled={disabled || !codeComplete}>
      {disabled ? 'Verifying…' : 'Verify code'}
    </button>
  </form>
}
export default function MfaVerificationForm(
    props: MfaVerificationProps,
  ) {
      const [useBackupCode, setUseBackupCode] = useState(false)

      const switchMethod = () => {
          if (props.verifying) return

          props.onErrorChange('')
          setUseBackupCode(previous => !previous)
      }

      return <>
          {useBackupCode
              ? <BackupCodeVerificationForm {...props} />
              : <TotpVerificationForm {...props} />
          }

          <button
              type="button"
              className="secondary"
              disabled={props.verifying}
              onClick={switchMethod}
          >
              {useBackupCode
                  ? 'Use authenticator code'
                  : 'Use a backup code'}
          </button>
      </>
  }
