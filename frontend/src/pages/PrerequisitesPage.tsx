import { useParams } from 'react-router-dom'
import PrerequisitesEditor from '../components/prerequisites/PrerequisitesEditor'

export default function PrerequisitesPage() {
  const { laboratoryId } = useParams<{ laboratoryId: string }>()

  if (!laboratoryId) {
    return <p role="alert">Laboratorija nije izabrana.</p>
  }

  return (
    <main>
      <h1>Preduslovi laboratorije</h1>
      <PrerequisitesEditor laboratoryId={laboratoryId} />
    </main>
  )
}