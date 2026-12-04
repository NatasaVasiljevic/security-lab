import { useCallback, useEffect, useRef, useState } from 'react'
import { useAuth } from '../auth/AuthContext'
import type { ApiError } from '../api/http'
import {
  COMMENT_MAX_LENGTH, actionErrorMessage, formatDateTime, getRevision, newIdempotencyKey,
  runRevisionAction, shortHash, type RevisionAction, type RevisionDetail,
} from '../api/revisions'
import { DecisionHistory, PersonLabel, StatusBadge } from '../components/RevisionBits'

type Props = { revisionId: string; onBack: () => void; onChanged?: () => void }

const SUCCESS: Record<RevisionAction, string> = {
  submit: 'Revizija je predata na pregled.',
  approve: 'Revizija je odobrena i objavljena.',
  return: 'Revizija je vraćena autoru na doradu.',
}

// REV-05: stranica jedne revizije. Recenzent odobrava ili vraca direktno odavde, bez dodatnih koraka:
// panel za odluku je odmah otvoren. Server i dalje odlucuje o pravima (allowedActions) i proverava svaku radnju.
export default function RevisionDetailPage({ revisionId, onBack, onChanged }: Props) {
  const { user } = useAuth()
  const [revision, setRevision] = useState<RevisionDetail | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [comment, setComment] = useState('')
  const [busy, setBusy] = useState<RevisionAction | null>(null)
  const [actionError, setActionError] = useState<ApiError | null>(null)
  const [success, setSuccess] = useState<string | null>(null)
  // Objava je nepovratna (dodeljuje broj revizije), pa odobrenje trazi potvrdu na istoj stranici.
  // Vracanje ostaje jedan klik.
  const [confirmingApprove, setConfirmingApprove] = useState(false)
  // Jedan Idempotency-Key po nameri korisnika; zadrzava se posle mrezne greske
  // da ponovni pokusaj ne napravi drugu odluku. Nova verzija obrazlozenja je nova namera.
  const keys = useRef<Partial<Record<RevisionAction, string>>>({})

  const load = useCallback(async () => {
    setLoadError(null)
    const r = await getRevision(revisionId)
    if (r.ok) setRevision(r.data)
    else setLoadError(actionErrorMessage(r.error.code, r.error.message))
  }, [revisionId])

  useEffect(() => { load() }, [load])

  function changeComment(value: string) {
    setComment(value)
    setConfirmingApprove(false)
    delete keys.current.approve
    delete keys.current.return
  }

  async function refresh() {
    setActionError(null)
    setSuccess(null)
    keys.current = {}
    await load()
  }

  async function run(action: RevisionAction) {
    if (!revision || busy) return
    if (action === 'return' && comment.trim() === '') {
      setActionError({ status: 400, code: 'comment_required', message: 'Unesite obrazloženje za autora.' })
      return
    }

    setConfirmingApprove(false)
    setBusy(action)
    setActionError(null)
    setSuccess(null)
    const key = keys.current[action] ?? (keys.current[action] = newIdempotencyKey())

    const r = await runRevisionAction(revision, action, key, action === 'submit' ? undefined : comment)
    setBusy(null)

    if (r.ok) {
      delete keys.current[action]
      setRevision(r.data)
      setComment('')
      setSuccess(SUCCESS[action])
      onChanged?.()
      return
    }
    // Konacan odgovor servera (4xx/5xx) -> nova namera dobija novi kljuc.
    if (r.error.status !== 0) delete keys.current[action]
    setActionError(r.error)
  }

  if (loadError) {
    return <section className="card">
      <button className="link" onClick={onBack}>← Nazad</button>
      <p className="alert alert-error" role="alert">{loadError}</p>
    </section>
  }
  if (!revision) return <section className="card"><p className="muted">Učitavanje…</p></section>

  const can = (a: RevisionAction) => revision.allowedActions.includes(a)
  const canDecide = can('approve') || can('return')
  const isStale = ['revision_changed', 'invalid_state', 'idempotency_key_reused'].includes(actionError?.code ?? '')
  const commentTooLong = comment.length > COMMENT_MAX_LENGTH
  const commentEmpty = comment.trim() === ''

  return (
    <>
      <section className="card">
        <button className="link" onClick={onBack}>← Nazad</button>
        <div className="card-head">
          <h2>{revision.labTitle}</h2>
          <StatusBadge status={revision.status} />
        </div>
        <dl className="meta">
          <dt>Kurs</dt><dd>{revision.courseName}</dd>
          <dt>Autor</dt><dd><PersonLabel person={revision.author} currentUserId={user?.userId} /></dd>
          <dt>Broj revizije</dt><dd>{revision.revisionNumber ?? 'dodeljuje se pri objavi'}</dd>
          <dt>Poslednja izmena</dt><dd>{revision.updatedAt ? formatDateTime(revision.updatedAt) : '—'}</dd>
          <dt>Heš sadržaja</dt><dd><code title={revision.contentHash}>{shortHash(revision.contentHash)}</code></dd>
          <dt>Politika</dt>
          <dd>{revision.policy.requiresSeparateApprover ? 'Obavezan drugi odobravalac (autor ne može sam da odobri)' : 'Autor može sam da objavi'}</dd>
        </dl>

        {revision.preview && (
          <section aria-label="Sadržaj revizije">
            <h3>Sadržaj revizije</h3>
            <p>{revision.preview.goal}</p>
            <ul>
              {revision.preview.events?.map((event, index) => event && (
                <li key={index}><code>{event.timestamp} {event.id}</code> {event.message}</li>
              ))}
            </ul>
            <p>{revision.preview.question}</p>
          </section>
        )}

        {success && <p className="alert alert-ok" role="status">{success}</p>}
        {actionError && (
          <div className="alert alert-error" role="alert">
            <p>{actionErrorMessage(actionError.code, actionError.message)}</p>
            {actionError.errors && actionError.errors.length > 0 && (
              <ul>{actionError.errors.map((e, i) => <li key={i}>{e.field ? <code>{e.field}</code> : null} {e.message}</li>)}</ul>
            )}
            {isStale && <button className="secondary" onClick={refresh}>Osveži reviziju</button>}
          </div>
        )}

        {can('submit') && (
          <div className="actions">
            <button onClick={() => run('submit')} disabled={busy != null}>
              {busy === 'submit' ? 'Predaja…' : 'Predaj na pregled'}
            </button>
          </div>
        )}

        {canDecide && (
          <div className="decision-form" aria-label="Odluka o reviziji" role="group">
            <h3>Odluka</h3>
            <label>
              Obrazloženje {can('return') && can('approve') ? '(obavezno kod vraćanja, opciono kod odobrenja)' : can('return') ? '(obavezno)' : '(opciono)'}
              <textarea
                rows={4}
                value={comment}
                onChange={e => changeComment(e.target.value)}
                maxLength={COMMENT_MAX_LENGTH + 100}
                aria-invalid={commentTooLong}
              />
            </label>
            <p className={`small ${commentTooLong ? 'error-text' : 'muted'}`}>{comment.length} / {COMMENT_MAX_LENGTH}</p>
            {can('approve') && (
              <p className="small muted">
                Odobravate sadržaj sa hešom <code>{shortHash(revision.contentHash)}</code>. Ako se sadržaj u međuvremenu promeni, server će odbiti odobrenje.
              </p>
            )}
            <div className="actions">
              {can('approve') && !confirmingApprove && (
                <button onClick={() => { setActionError(null); setSuccess(null); setConfirmingApprove(true) }} disabled={busy != null || commentTooLong}>
                  {busy === 'approve' ? 'Odobravanje…' : 'Odobri i objavi'}
                </button>
              )}
              {can('return') && !confirmingApprove && (
                <button className="secondary" onClick={() => run('return')} disabled={busy != null || commentTooLong || commentEmpty}>
                  {busy === 'return' ? 'Vraćanje…' : 'Vrati na doradu'}
                </button>
              )}
            </div>
            {confirmingApprove && (
              <div className="alert alert-warn" role="alertdialog" aria-label="Potvrda objave">
                <p>
                  Objava je nepovratna: revizija dobija broj i postaje vidljiva studentima.
                  Objavljuje se sadržaj sa hešom <code>{shortHash(revision.contentHash)}</code>.
                </p>
                <p>{commentEmpty ? 'Odobrenje bez obrazloženja.' : <>Obrazloženje odobrenja: <q>{comment.trim()}</q></>}</p>
                <div className="actions">
                  <button onClick={() => run('approve')} disabled={busy != null}>Potvrdi objavu</button>
                  <button className="secondary" onClick={() => setConfirmingApprove(false)} disabled={busy != null}>Odustani</button>
                </div>
              </div>
            )}
          </div>
        )}

        {!can('submit') && !canDecide && <p className="muted">Nemate dostupnih radnji nad ovom revizijom.</p>}
      </section>

      <section className="card">
        <h2>Istorija odluka</h2>
        <DecisionHistory decisions={revision.decisions} currentUserId={user?.userId} />
      </section>
    </>
  )
}