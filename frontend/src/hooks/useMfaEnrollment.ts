import { useRef, useState } from 'react'
import { useAuth } from '../auth/AuthContext'
import { confirmMfaEnrollment, startMfaEnrollment } from '../api/mfa'
import type { MfaSetup } from '../api/mfa'
import { TOTP_CODE_LENGTH } from '../components/mfa/TotpCodeField'

export type MfaStage =
    | { name: 'intro' }
    | { name: 'setup'; setup: MfaSetup }
    | { name: 'pending' }
    | { name: 'enabled' }
    | { name: 'already_enabled' }

export type MfaErrorKind = 
    | 'missingPassword' | 'wrongPassword' |'incomplete' | 'invalidCode' | 'stillValid' | 'stillPending' | 'csrf' | 'forbidden' | 'unavailable' | 'error'

/** A new object for every failure, so the screen can react also when the same kind happens twice. */
export type MfaError = { kind: MfaErrorKind }

/**
 * US-20: state and steps of the TOTP enrollment. The secret lives only in this state; nothing is written to web
 * storage, and the secret is dropped as soon as MFA is enabled.
 */
export function useMfaEnrollment() { 
    const { request } = useAuth()
    const [stage, setStage] = useState<MfaStage>({ name: 'intro' })
    const [code, setCode] = useState('')
    const [error, setError] = useState<MfaError>()
    const [busy, setBusy] = useState(false)
    const inFlight = useRef(false)

    const fail = (kind: MfaErrorKind) => setError({ kind })

    // One request at a time: a second enrollment would be refused as pending and hide the first key.
    async function run(action: () => Promise<void>) {
        if (inFlight.current) return

        inFlight.current = true
        setBusy(true)
        setError(undefined)
        await action() // the API calls always resolve: a failed request is an 'error' outcome
        inFlight.current = false
        setBusy(false)
    }

    const start = (password: string) => run(async () => {
        if(!password) {
            fail('missingPassword')
            return
        }

        const outcome = await startMfaEnrollment(password, request)
        switch (outcome.kind) {
            case 'ok':
                setCode('')
                setStage({ name: 'setup', setup: outcome.setup })
                break
            case 'wrong_password':
                fail('wrongPassword')
                break
            case 'pending':
                // Keep a key that is already on screen: the server will not send it again.
                if (stage.name === 'setup') fail('stillValid')
                else if (stage.name === 'pending') fail('stillPending')
                else setStage({ name: 'pending' })
                break
            case 'already_enabled':
                setStage({ name: 'already_enabled' })
                break
            case 'unauthenticated':
                break // `request` has already signed the user out
            default:
                fail(outcome.kind)
        }
    })

    async function confirm() {
        if (code.length !== TOTP_CODE_LENGTH) {
            fail('incomplete')
            return
        }

        await run(async () => {
            const outcome = await confirmMfaEnrollment(code, request)
            switch (outcome.kind) {
                case 'enabled':
                    setCode('')
                    setStage({ name: 'enabled' })
                    break
                case 'invalid_code':
                    setCode('')
                    fail('invalidCode')
                    break
                case 'unauthenticated':
                    break
                default:
                    fail(outcome.kind)
        }
    })
  }

  return { stage, code, setCode, error, busy, start, confirm }
}