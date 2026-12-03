import { useEffect, useRef } from 'react'
import { QRCodeSVG } from 'qrcode.react'
import type { MfaSetup } from '../../api/mfa'

/** Groups of four are easier to type by hand; authenticator apps ignore the spaces. */
const groupKey = (secret: string) => secret.replace(/.{4}(?=.)/g, '$& ')

/** US-20: the QR code is drawn here, in the browser; the secret is not sent to another service. */
export default function MfaSetupKey({ setup }: { setup: MfaSetup }) {
  const heading = useRef<HTMLHeadingElement>(null)

  useEffect(() => {
    heading.current?.focus()
  }, [])

  return <section>
    <h2 ref={heading} tabIndex={-1}>1. Add the account to your app</h2>
    <p>Scan the QR code with your authenticator app. It is shown only once.</p>
    <QRCodeSVG className="mfa-qr" value={setup.uri} size={208} marginSize={4}
      role="img" title="QR code for your authenticator app" />
    <p>Cannot scan it? Enter this key manually (time-based, 6 digits):</p>
    <p><code className="mfa-key">{groupKey(setup.secret)}</code></p>
  </section>
}