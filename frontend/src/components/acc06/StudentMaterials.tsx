import { useState } from 'react'
import { listVisibleMaterials, readMaterial } from '../../api/acc06'
import type { Material, Send } from '../../api/acc06'
import { useTeam21Action } from '../../hooks/useTeam21Action'

type Props = {
  send: Send
  courseId: string
}

/**
 * Material references the server lets the signed-in user see in one course. Only type and id are
 * shown: the content of assignments and attachments is served by their owner modules, and ACC-06
 * does not protect that content by itself.
 */
export default function StudentMaterials({ send, courseId }: Props) {
  const [materials, setMaterials] = useState<Material[] | null>(null)
  const [opened, setOpened] = useState<Material | null>(null)
  const [error, setError] = useState('')
  const { busy, run } = useTeam21Action()

  async function loadMaterials() {
    setOpened(null)
    setError('')
    const outcome = await run(signal => listVisibleMaterials(send, courseId, signal))
    if (!outcome) return

    if (outcome.ok) {
      setMaterials(outcome.value)
    } else {
      setMaterials(null)
      setError(outcome.error.kind === 'notFound' ? 'Kurs nije dostupan.' : outcome.error.message)
    }
  }

  async function openMaterial(material: Material) {
    setOpened(null)
    setError('')
    const outcome = await run(signal => readMaterial(send, material, signal))
    if (!outcome) return

    if (outcome.ok) {
      setOpened(outcome.value)
      return
    }

    // A 404 does not say why: this material may be closed, or the whole course may be gone for this
    // user. The list is dropped, so no reference stays visible that the server may no longer allow.
    if (['notFound', 'unauthorized', 'forbidden'].includes(outcome.error.kind)) setMaterials(null)
    setError(outcome.error.kind === 'notFound'
      ? 'Materijal nije dostupan. Učitaj listu ponovo.'
      : outcome.error.message)
  }

  return (
    <>
      <fieldset className="work-panel" disabled={busy}>
        <legend>Vidljivi materijali</legend>

        <p className="hint">
          Prikazuju se samo reference materijala (vrsta i ID). Sadržaj zadataka i priloga isporučuju
          moduli koji ih poseduju; podešavanje publike materijala još nije dostupno.
        </p>

        <button type="button" onClick={() => void loadMaterials()}>
          Učitaj vidljive materijale
        </button>

        {materials?.length === 0 && <p className="hint">Nema vidljivih materijala.</p>}

        {materials && materials.length > 0 && (
          <ul aria-label="Vidljivi materijali">
            {materials.map(material => (
              <li key={`${material.type}:${material.materialId}`}>
                <div className="action-row">
                  <span className="hint">
                    {material.type} · <code>{material.materialId}</code>
                  </span>

                  <button
                    type="button"
                    className="secondary"
                    aria-label={`Proveri pristup materijalu ${material.materialId}`}
                    onClick={() => void openMaterial(material)}
                  >
                    Proveri pristup
                  </button>
                </div>
              </li>
            ))}
          </ul>
        )}
      </fieldset>

      <div className={`result${error ? ' error' : ''}`} role="status" aria-live="polite">
        {busy && 'Zahtev je u toku…'}
        {error && <p>{error}</p>}
        {opened && (
          <p>
            Pristup referenci je dozvoljen: {opened.type} · <code>{opened.materialId}</code>
          </p>
        )}
      </div>
    </>
  )
}
