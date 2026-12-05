import { SubmitEvent, useRef, useState } from 'react';
import { useAuth } from '../auth/AuthContext'
import { parseRetryAfter } from '../api/http'
import { formatSeconds, useCountdown } from '../hooks/useCountdown'

type Props = {
  onSuccess: () => boolean
  onMfaRequired: () => void
  onMfaEnrollmentRequired: () => void
  onLoginAttempt: () => void
}

const GENERIC_ERROR = 'Incorrect email or password.'
const RESPONSE_ERROR = 'Login could not be verified. Please try again.'
// US-15: login answers 403 only when the CSRF check refused it, before the password is read, even after
// csrfFetch fetched a new token and retried once. It says nothing about the account.
const CSRF_ERROR = 'Security check failed. Refresh the page and try again.'

type LoginResponse = {
  userId: string
  mfaRequired: boolean
  mfaEnrollmentRequired?: boolean
}

function isLoginResponse(value: unknown): value is LoginResponse {
  return typeof value === 'object'
    && value !== null
    && 'userId' in value
    && typeof value.userId === 'string'
    && 'mfaRequired' in value
    && typeof value.mfaRequired === 'boolean'
    && (!('mfaEnrollmentRequired' in value) || typeof value.mfaEnrollmentRequired === 'boolean')
}

export default function LoginForm({ onSuccess, onMfaRequired, onMfaEnrollmentRequired, onLoginAttempt }: Props) {
  const { request } = useAuth()
  const [email, setEmail] = useState('')
	const [password, setPassword] = useState('')
	const [error, setError] = useState('')
	const [loading, setLoading] = useState(false)
	const inFlight = useRef(false)
	// IDN-05: posle 429 forma ceka Retry-After. Ovo je samo UX; limit sprovodi server.
	const [blockedUntil, setBlockedUntil] = useState<number | null>(null)
	const remaining = useCountdown(blockedUntil)
	const throttled = remaining > 0

	const handleSubmit = async (e: SubmitEvent<HTMLFormElement>): Promise<boolean> => {
		e.preventDefault()
		if(inFlight.current || throttled) return false
		inFlight.current = true
		setLoading(true)
		setError('')
		onLoginAttempt()

		const result = await request('/api/auth/login', {
			method: 'POST',
			headers: { 'Content-Type': 'application/json' },
			body: JSON.stringify({ email, password })
		})
		.then(response => ({ response, ok: response.ok, status: response.status, retryAfter: response.headers.get('Retry-After') }))
		.catch(() => ({ response: null, ok: false, status: 0, retryAfter: null }))

		inFlight.current = false
		setLoading(false)
		if(result.ok && result.response) {
			let body: unknown
			try {
				body = await result.response.json()
			} catch {
				setError(RESPONSE_ERROR)
				return false
			}
			if (!isLoginResponse(body)) {
				setError(RESPONSE_ERROR)
				return false
			}
			if (body.mfaEnrollmentRequired) {
				onMfaEnrollmentRequired()
				return true
			}
			if (body.mfaRequired) {
				onMfaRequired()
				return true
			}
			return onSuccess()
		}
		if(result.status === 429) {
			setBlockedUntil(Date.now() + parseRetryAfter(result.retryAfter) * 1000)
			return false
		}
		setError(result.status === 403 ? CSRF_ERROR : GENERIC_ERROR)
		return false
	}

	return <form className="login-form" onSubmit={handleSubmit}>
		<div className="login-field">
			<label htmlFor="login-email">E-mail:</label>
			<input id="login-email" type="email" required
				value={email} onChange={e => setEmail(e.target.value)} />
		</div>

		<div className="login-field">
			<label htmlFor="login-password">Password:</label>
			<input id="login-password" type="password" required
				value={password} onChange={e => setPassword(e.target.value)} />
		</div>

		{throttled && <p className="login-throttle" role="alert" data-testid="throttle-message">
			<span className="login-throttle-icon" aria-hidden="true">⏳</span>
			<span>Too many login attempts. Please try again later (in <strong>{formatSeconds(remaining)}</strong>).</span>
		</p>}
		{!throttled && error !== '' && <p className="login-error" role="alert">{error}</p>}

		<button type="submit" disabled={loading || throttled}>
			{loading ? "Logging in..." : throttled ? `Wait ${formatSeconds(remaining)}` : "Log in"}
		</button>

	</form>
}