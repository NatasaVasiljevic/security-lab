import {
    Navigate,
    useLocation,
} from 'react-router-dom'
import { useAuth } from '../auth/AuthContext'
import { getStudentLab } from './api'
import type { LabDevUser } from './api'
import LabView from './LabView'
import StudentPrerequisites from '../components/prerequisites/StudentPrerequisites'

type StudentLabPageProps = {
    labId: string
    user: LabDevUser
}

export default function StudentLabPage({
    labId,
    user,
}: StudentLabPageProps) {
    const location = useLocation()
    const { user: sessionUser, isLoading } = useAuth()
    const returnPath = location.pathname + location.search

    const mockMode =
        import.meta.env.DEV &&
        import.meta.env.MODE === 'mock'

    if (!mockMode && isLoading) {
        return <p role="status">Provera prijave…</p>
    }

    if (!mockMode && sessionUser === null) {
        return (
            <Navigate
                to="/login"
                replace
                state={{ from: returnPath }}
            />
        )
    }

    let sessionKey = 'mock'

    if (!mockMode && sessionUser !== null) {
        sessionKey = sessionUser.userId
    }

    return (
        <section
            className="card"
            aria-label="Studentski prikaz laboratorije"
        >
            <LabView
                key={JSON.stringify([
                    'lab-view',
                    labId,
                    user,
                    sessionKey,
                ])}
                labId={labId}
                user={user}
                load={getStudentLab}
            />

            <StudentPrerequisites
                key={JSON.stringify([
                    'prerequisites',
                    labId,
                    user,
                    sessionKey,
                ])}
                laboratoryId={labId}
            />
        </section>
    )
}