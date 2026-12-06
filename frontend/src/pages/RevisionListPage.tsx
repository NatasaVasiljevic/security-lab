import { useCallback, useEffect, useState } from 'react'
import type { ApiResult } from '../api/http'
import { formatDateTime, type RevisionSummary } from '../api/revisions'
import { PersonLabel, StatusBadge } from '../components/RevisionBits'

type Props = {
  title: string
  description?: string
  emptyText: string
  load: () => Promise<ApiResult<RevisionSummary[]>>
  onOpen: (id: string) => void
}

export default function RevisionListPage({ title, description, emptyText, load, onOpen }: Props) {
  const [items, setItems] = useState<RevisionSummary[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)

  const refresh = useCallback(async () => {
    setLoading(true)
    setError(null)
    const r = await load()
    setLoading(false)
    if (r.ok) setItems(r.data)
    else setError(r.error.message)
  }, [load])

  useEffect(() => { refresh() }, [refresh])

  return (
    <section className="card rev-card">
      <div className="rev-card-head">
        <div>
          <h2>{title}</h2>
          {description && <p className="rev-card-text">{description}</p>}
        </div>
        <button type="button" className="rev-btn rev-btn-ghost" onClick={refresh} disabled={loading}>
          <span aria-hidden="true">↻</span> Osveži
        </button>
      </div>

      {loading && items == null && <p className="rev-loading">Učitavanje…</p>}
      {error && <p className="alert alert-error" role="alert">{error}</p>}
      {items != null && items.length === 0 && !error && (
        <div className="rev-empty">
          <span className="rev-empty-icon" aria-hidden="true">✓</span>
          <p>{emptyText}</p>
        </div>
      )}

      {items != null && items.length > 0 && (
        <div className="rev-table-wrap">
          <table className="rev-table">
            <thead>
              <tr><th>Laboratorija</th><th>Kurs</th><th>Autor</th><th>Status</th><th>Predata</th><th><span className="rev-sr">Radnja</span></th></tr>
            </thead>
            <tbody>
              {items.map(r => (
                <tr key={r.id}>
                  <td className="rev-table-title">{r.labTitle}</td>
                  <td>{r.courseName}</td>
                  <td><PersonLabel person={r.author} /></td>
                  <td><StatusBadge status={r.status} /></td>
                  <td className="rev-table-date">{r.submittedAt ? formatDateTime(r.submittedAt) : '—'}</td>
                  <td className="rev-table-action">
                    <button type="button" className="rev-btn rev-btn-small" onClick={() => onOpen(r.id)} aria-label={`Otvori ${r.labTitle}`}>
                      Otvori <span aria-hidden="true">→</span>
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  )
}