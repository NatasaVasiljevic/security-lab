import { DECISION_LABELS, STATUS_LABELS, formatDateTime, shortHash, type Decision, type Person, type RevisionStatus } from '../api/revisions'

export function StatusBadge({ status }: { status: RevisionStatus }) {
  return <span className={`badge badge-${status.toLowerCase()}`}>{STATUS_LABELS[status] ?? status}</span>
}

/**
 * Ko: email koji vraca API. Dok backend vraca samo ID kao ime, prikazuje se skraceni ID.
 * Trenutni korisnik dobija oznaku "(vi)".
 */
export function personName(person: Person): string {
  const name = person.displayName?.trim()
  if (!name || name === person.id) return `korisnik ${person.id.slice(0, 8)}…`
  return name
}

export function PersonLabel({ person, currentUserId }: { person: Person; currentUserId?: string | null }) {
  const isMe = currentUserId != null && currentUserId.toLowerCase() === person.id.toLowerCase()
  return <span title={person.id}>{personName(person)}{isMe && <strong> (vi)</strong>}</span>
}

/**
 * REV-05 / AUD-02: istorija odluka, najnovija prva. Za svaku odluku: ko, kada, zasto (obrazlozenje),
 * nad kojim sadrzajem (hes) i koji broj revizije je dodeljen. Obrazlozenje je uvek obican tekst (React ga escapuje).
 */
export function DecisionHistory({ decisions, currentUserId }: { decisions: Decision[]; currentUserId?: string | null }) {
  if (decisions.length === 0) return <p className="muted">Još nema odluka za ovu reviziju.</p>

  const newestFirst = [...decisions].sort((a, b) => Date.parse(b.at) - Date.parse(a.at))

  return (
    <ol className="timeline" aria-label="Istorija odluka">
      {newestFirst.map(d => (
        <li key={d.id} className={`timeline-item timeline-${d.type.toLowerCase()}`}>
          <div className="timeline-head">
            <strong>{DECISION_LABELS[d.type] ?? d.type}</strong>
            {d.revisionNumber != null && <span className="pill">revizija br. {d.revisionNumber}</span>}
          </div>
          <dl className="decision-meta small">
            <dt>Ko</dt><dd><PersonLabel person={d.actor} currentUserId={currentUserId} /></dd>
            <dt>Kada</dt><dd><time dateTime={d.at}>{formatDateTime(d.at)}</time></dd>
            <dt>Sadržaj</dt><dd><code title={d.contentHash}>{shortHash(d.contentHash)}</code></dd>
          </dl>
          {d.type !== 'Submitted' && (d.comment
            ? <div className="decision-reason"><span className="small muted">Obrazloženje</span><p className="comment">{d.comment}</p></div>
            : <p className="small muted">Bez obrazloženja.</p>)}
        </li>
      ))}
    </ol>
  )
}