import { DECISION_LABELS, STATUS_LABELS, formatDateTime, shortHash, type Decision, type Person, type RevisionStatus } from '../api/revisions'

export function StatusBadge({ status }: { status: RevisionStatus }) {
  return <span className={`badge badge-${status.toLowerCase()}`}>{STATUS_LABELS[status] ?? status}</span>
}


export function personName(person: Person): string {
  const name = person.displayName?.trim()
  if (!name || name === person.id) return `korisnik ${person.id.slice(0, 8)}…`
  return name
}

export function PersonLabel({ person, currentUserId }: { person: Person; currentUserId?: string | null }) {
  const isMe = currentUserId != null && currentUserId.toLowerCase() === person.id.toLowerCase()
  return <span title={person.id}>{personName(person)}{isMe && <strong> (vi)</strong>}</span>
}


export function DecisionHistory({ decisions, currentUserId }: { decisions: Decision[]; currentUserId?: string | null }) {
  if (decisions.length === 0) return <p className="rev-hint">Još nema odluka za ovu reviziju.</p>

  const newestFirst = [...decisions].sort((a, b) => Date.parse(b.at) - Date.parse(a.at))

  return (
    <ol className="rev-timeline" aria-label="Istorija odluka">
      {newestFirst.map(d => (
        <li key={d.id} className={`rev-timeline-item rev-timeline-${d.type.toLowerCase()}`}>
          <span className="rev-timeline-dot" aria-hidden="true" />
          <div className="rev-timeline-head">
            <strong>{DECISION_LABELS[d.type] ?? d.type}</strong>
            {d.revisionNumber != null && <span className="rev-pill">revizija br. {d.revisionNumber}</span>}
          </div>
          <dl className="rev-timeline-meta">
            <div><dt>Ko</dt><dd><PersonLabel person={d.actor} currentUserId={currentUserId} /></dd></div>
            <div><dt>Kada</dt><dd><time dateTime={d.at}>{formatDateTime(d.at)}</time></dd></div>
            <div><dt>Sadržaj</dt><dd><code title={d.contentHash}>{shortHash(d.contentHash)}</code></dd></div>
          </dl>
          {d.type !== 'Submitted' && (d.comment
            ? <div className="rev-timeline-reason"><span className="rev-label-hint">Obrazloženje</span><p className="rev-comment">{d.comment}</p></div>
            : <p className="rev-hint">Bez obrazloženja.</p>)}
        </li>
      ))}
    </ol>
  )
}