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


export default function RevisionDetailPage({ revisionId, onBack, onChanged }: Props) {
  const { user } = useAuth()
  const [revision, setRevision] = useState<RevisionDetail | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [comment, setComment] = useState('')
  const [busy, setBusy] = useState<RevisionAction | null>(null)
  const [actionError, setActionError] = useState<ApiError | null>(null)
  const [success, setSuccess] = useState<string | null>(null)
 
  const [confirmingApprove, setConfirmingApprove] = useState(false)
 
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
    if (r.error.status !== 0) delete keys.current[action]
    setActionError(r.error)
  }

  if (loadError) {
    return <section className="card rev-card">
      <button type="button" className="rev-back" onClick={onBack}>← Nazad</button>
      <p className="alert alert-error" role="alert">{loadError}</p>
    </section>
  }
  if (!revision) return <section className="card rev-card"><p className="rev-loading">Učitavanje…</p></section>

  const can = (a: RevisionAction) => revision.allowedActions.includes(a)
  const canDecide = can('approve') || can('return')
  const isStale = ['revision_changed', 'invalid_state', 'idempotency_key_reused'].includes(actionError?.code ?? '')
  const commentTooLong = comment.length > COMMENT_MAX_LENGTH
  const commentEmpty = comment.trim() === ''

  return (
    <>
      <button type="button" className="rev-back" onClick={onBack}>← Nazad</button>
      <header className="rev-detail-head">
        <div>
          <p className="rev-eyebrow">{revision.courseName}</p>
          <h2>{revision.labTitle}</h2>
        </div>
        <StatusBadge status={revision.status} />
      </header>

      <div className="rev-grid">
        <div className="rev-main">
          <section className="card rev-card">
            <h3 className="rev-section-title">Podaci o reviziji</h3>
            <dl className="rev-facts">
              <div><dt>Autor</dt><dd><PersonLabel person={revision.author} currentUserId={user?.userId} /></dd></div>
              <div><dt>Broj revizije</dt><dd>{revision.revisionNumber ?? 'dodeljuje se pri objavi'}</dd></div>
              <div><dt>Poslednja izmena</dt><dd>{revision.updatedAt ? formatDateTime(revision.updatedAt) : '—'}</dd></div>
              <div><dt>Heš sadržaja</dt><dd><code title={revision.contentHash}>{shortHash(revision.contentHash)}</code></dd></div>
              <div className="rev-facts-wide"><dt>Politika</dt>
                <dd>{revision.policy.requiresSeparateApprover ? 'Obavezan drugi odobravalac (autor ne može sam da odobri)' : 'Autor može sam da objavi'}</dd></div>
            </dl>
          </section>

          {revision.preview && (
            <section className="card rev-card" aria-label="Sadržaj revizije">
              <h3 className="rev-section-title">Sadržaj revizije</h3>
              <p className="rev-preview-goal">{revision.preview.goal}</p>
              <ul className="rev-events">
                {revision.preview.events?.map((event, index) => event && (
                  <li key={index}><code>{event.timestamp}</code><code>{event.id}</code><span>{event.message}</span></li>
                ))}
              </ul>
              <p className="rev-preview-question">{revision.preview.question}</p>
            </section>
          )}

          <section className="card rev-card">
            <h2 className="rev-section-title">Istorija odluka</h2>
            <DecisionHistory decisions={revision.decisions} currentUserId={user?.userId} />
          </section>
        </div>

        <aside className="rev-side">
          <section className="card rev-card rev-decision">
            {success && <p className="alert alert-ok" role="status">{success}</p>}
            {actionError && (
              <div className="alert alert-error" role="alert">
                <p>{actionErrorMessage(actionError.code, actionError.message)}</p>
                {actionError.errors && actionError.errors.length > 0 && (
                  <ul>{actionError.errors.map((e, i) => <li key={i}>{e.field ? <code>{e.field}</code> : null} {e.message}</li>)}</ul>
                )}
                {isStale && <button type="button" className="rev-btn rev-btn-ghost" onClick={refresh}>Osveži reviziju</button>}
              </div>
            )}

            {can('submit') && (
              <div className="rev-decision-body">
                <h3 className="rev-section-title">Predaja</h3>
                <p className="rev-hint">Kada predate izmenu, drugi nastavnik je pregleda i odobrava ili vraća.</p>
                <button type="button" className="rev-btn rev-btn-primary rev-btn-block" onClick={() => run('submit')} disabled={busy != null}>
                  {busy === 'submit' ? 'Predaja…' : 'Predaj na pregled'}
                </button>
              </div>
            )}

            {canDecide && (
              <div className="rev-decision-body" aria-label="Odluka o reviziji" role="group">
                <h3 className="rev-section-title">Odluka</h3>
                <label className="rev-label">
                  Obrazloženje
                  <span className="rev-label-hint">{can('return') && can('approve') ? 'obavezno kod vraćanja, opciono kod odobrenja' : can('return') ? 'obavezno' : 'opciono'}</span>
                  <textarea
                    className="rev-textarea"
                    rows={5}
                    value={comment}
                    onChange={e => changeComment(e.target.value)}
                    maxLength={COMMENT_MAX_LENGTH + 100}
                    aria-invalid={commentTooLong}
                    placeholder="Npr. šta autor treba da ispravi…"
                  />
                </label>
                <p className={`rev-counter ${commentTooLong ? 'is-over' : ''}`}>{comment.length} / {COMMENT_MAX_LENGTH}</p>
                {can('approve') && (
                  <p className="rev-hint">
                    Odobravate sadržaj sa hešom <code>{shortHash(revision.contentHash)}</code>. Ako se sadržaj u međuvremenu promeni, server će odbiti odobrenje.
                  </p>
                )}
                {!confirmingApprove && (
                  <div className="rev-actions">
                    {can('approve') && (
                      <button type="button" className="rev-btn rev-btn-approve" onClick={() => { setActionError(null); setSuccess(null); setConfirmingApprove(true) }} disabled={busy != null || commentTooLong}>
                        {busy === 'approve' ? 'Odobravanje…' : 'Odobri i objavi'}
                      </button>
                    )}
                    {can('return') && (
                      <button type="button" className="rev-btn rev-btn-return" onClick={() => run('return')} disabled={busy != null || commentTooLong || commentEmpty}>
                        {busy === 'return' ? 'Vraćanje…' : 'Vrati na doradu'}
                      </button>
                    )}
                  </div>
                )}
                {confirmingApprove && (
                  <div className="rev-confirm" role="alertdialog" aria-label="Potvrda objave">
                    <p className="rev-confirm-title">Potvrdite objavu</p>
                    <p>
                      Objava je nepovratna: revizija dobija broj i postaje vidljiva studentima.
                      Objavljuje se sadržaj sa hešom <code>{shortHash(revision.contentHash)}</code>.
                    </p>
                    <p>{commentEmpty ? 'Odobrenje bez obrazloženja.' : <>Obrazloženje odobrenja: <q>{comment.trim()}</q></>}</p>
                    <div className="rev-actions">
                      <button type="button" className="rev-btn rev-btn-approve" onClick={() => run('approve')} disabled={busy != null}>Potvrdi objavu</button>
                      <button type="button" className="rev-btn rev-btn-ghost" onClick={() => setConfirmingApprove(false)} disabled={busy != null}>Odustani</button>
                    </div>
                  </div>
                )}
              </div>
            )}

            {!can('submit') && !canDecide && (
              <div className="rev-decision-body">
                <h3 className="rev-section-title">Odluka</h3>
                <p className="rev-hint">Nemate dostupnih radnji nad ovom revizijom.</p>
              </div>
            )}
          </section>
        </aside>
      </div>
    </>
  )
}