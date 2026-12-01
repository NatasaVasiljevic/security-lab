import { useLocation, useNavigate, Routes, Route } from 'react-router-dom'
import { useEffect, useRef, useState } from 'react'
import { AuthProvider, useAuth } from './auth/AuthContext'
import { apiRequest } from './api/http'
import { getMyRevisions, getPendingReviews } from './api/revisions'
import AppShell from './components/AppShell'
import LandingPage from './components/LandingPage'
import CourseworkKt1 from './components/CourseworkKt1'
import LabsSection from './components/labs/LabsSection'
import ProtectedRoute from './components/ProtectedRoute'
import ProtectedApp from './components/ProtectedApp'
import LoginPage from './login/page'
import CoursesPage from './pages/CoursesPage'
import RevisionDetailPage from './pages/RevisionDetailPage'
import RevisionListPage from './pages/RevisionListPage'
import LabCatalog from './components/catalog/LabCatalog'
import DraftsPage from './pages/DraftsPage'
import AuthoringSection from './components/authoring/AuthoringSection'
import LabVisibilitySection from './labs/LabVisibilitySection'
import TeacherMetadataPage from './pages/TeacherMetadataPage'
import CompetenciesPage from './pages/CompetenciesPage'
import SessionsPage from './pages/SessionsPage'
import LoginHistoryPage from './pages/LoginHistoryPage'
import PrerequisitesPage from './pages/PrerequisitesPage'

type LoginRouteProps = {
  mfaPending: boolean
  setMfaPending: (pending: boolean) => void
  mfaEnrollmentRequired: boolean
  setMfaEnrollmentRequired: (required: boolean) => void
  verifying: boolean
  setVerifying: (verifying: boolean) => void
}

function LoginRoute({
  mfaPending,
  setMfaPending,
  mfaEnrollmentRequired,
  setMfaEnrollmentRequired,
  verifying,
  setVerifying
}: LoginRouteProps) {
  const navigate = useNavigate()
  const location = useLocation()
  const { refreshUser, logout } = useAuth()
  const [signInError, setSignInError] = useState('')
  const [restarting, setRestarting] = useState(false)
  const restartInFlight = useRef(false)
  const isMounted = useRef(false)

  useEffect(() => {
    isMounted.current = true
    return () => { isMounted.current = false }
  }, [])

  const completeSignIn = async () => {
    if (isMounted.current) setSignInError('')
    try {
      await refreshUser()
      setMfaPending(false)
      setMfaEnrollmentRequired(false)
      if (!isMounted.current) return
      const from: unknown = location.state?.from
      navigate(typeof from === 'string' && from.startsWith('/') && !from.startsWith('//') ? from : '/access-demo')
    } catch {
      setMfaPending(false)
      setMfaEnrollmentRequired(false)
      if (!isMounted.current) return
      setSignInError('Login succeeded, but the session could not be verified. Please try again.')
    }
  }

  return <>
    <LoginPage
      mfaPending={mfaPending}
      mfaEnrollmentRequired={mfaEnrollmentRequired}
      signInError={signInError}
      restarting={restarting}
      verifying={verifying}
      onVerifyingChange={setVerifying}
      onLoginAttempt={() => setSignInError('')}
      onMfaAttempt={() => setSignInError('')}
      onSessionExpired={() => {
        setMfaPending(false)
        setMfaEnrollmentRequired(false)
        setSignInError('Your sign-in has expired. Please sign in again.')
      }}
      onMfaRequired={() => {
        setSignInError('')
        setMfaEnrollmentRequired(false)
        setMfaPending(true)
      }}
      onMfaEnrollmentRequired={() => {
        setSignInError('')
        setMfaPending(false)
        setMfaEnrollmentRequired(true)
      }}
      onRestart={async () => {
        if (restartInFlight.current) return
        restartInFlight.current = true
        setRestarting(true)
        setSignInError('')
        try {
          await logout()
        } catch {
          setSignInError('Could not end the previous sign-in. Please try again.')
        } finally {
          setMfaPending(false)
          setMfaEnrollmentRequired(false)
          setRestarting(false)
          restartInFlight.current = false
        }
      }}
      onMfaSuccess={completeSignIn}
      onSuccess={() => {
        void completeSignIn()
        return true
      }}
    />
  </>
}

function HealthStatus() {
  const [health, setHealth] = useState('Provera API-ja…')

  useEffect(() => {
    apiRequest<{ status: string }>('GET', '/api/health').then(r =>
      setHealth(!r.ok ? 'API nije dostupan (pokrenite backend).' : r.data.status === 'ok' ? 'API dostupan' : 'API nije spreman'))
  }, [])

  return <section className="card"><h2>Status razvoja</h2><p>{health}</p></section>
}

type RevisionView = { tab: 'pending' | 'mine'; revisionId?: string }

// REV-05 revision review screens; the session cookie authenticates their API calls.
function RevisionsSection() {
  const [view, setView] = useState<RevisionView>({ tab: 'pending' })

  return <>
    <nav className="tabs" aria-label="Revizije">
      <button className={view.tab === 'pending' ? 'tab active' : 'tab'} onClick={() => setView({ tab: 'pending' })}>Na čekanju</button>
      <button className={view.tab === 'mine' ? 'tab active' : 'tab'} onClick={() => setView({ tab: 'mine' })}>Moje revizije</button>
    </nav>

    {view.revisionId
      ? <RevisionDetailPage
          key={view.revisionId}
          revisionId={view.revisionId}
          onBack={() => setView({ tab: view.tab })}
        />
      : view.tab === 'pending'
        ? <RevisionListPage
            key="pending"
            title="Revizije na čekanju"
            description="Revizije predate na pregled u kursevima u kojima imate pravo pregleda. Sopstvenu reviziju ne možete sami da odobrite kada politika kursa zahteva drugog odobravaoca."
            emptyText="Nema revizija koje čekaju pregled."
            load={getPendingReviews}
            onOpen={id => setView({ tab: 'pending', revisionId: id })}
          />
        : <RevisionListPage
            key="mine"
            title="Moje revizije"
            description="Nacrti i revizije koje ste predali na pregled."
            emptyText="Nemate nacrta ni revizija na pregledu."
            load={getMyRevisions}
            onOpen={id => setView({ tab: 'mine', revisionId: id })}
          />}
  </>
}

export default function App() {
  const [mfaPending, setMfaPending] = useState(false)
  const [mfaEnrollmentRequired, setMfaEnrollmentRequired] = useState(false)
  const [verifying, setVerifying] = useState(false)

  return <AuthProvider>
    <Routes>
      <Route element={<AppShell />}>
        <Route index element={<>
          <LandingPage />
          <HealthStatus />

          <CourseworkKt1 />
          <LabsSection />
          <CoursesPage />
          <LabVisibilitySection />
          <AuthoringSection />

        </>} />
        <Route path="teacher/labs/new" element={<TeacherMetadataPage />} />
        <Route path="teacher/labs/:labId/edit" element={<TeacherMetadataPage />} />
        <Route path="login" element={
          <LoginRoute
            mfaPending={mfaPending}
            setMfaPending={setMfaPending}
            mfaEnrollmentRequired={mfaEnrollmentRequired}
            setMfaEnrollmentRequired={setMfaEnrollmentRequired}
            verifying={verifying}
            setVerifying={setVerifying}
          />
        } />
        <Route element={<ProtectedRoute />}>
          <Route path="laboratories/:laboratoryId/competencies" element={<CompetenciesPage />} />
          <Route
            path="laboratories/:laboratoryId/prerequisites/edit"
            element={<PrerequisitesPage />}
          />
          <Route path="account/sessions" element={<SessionsPage />} />
          <Route path="access-demo" element={<><ProtectedApp /><RevisionsSection /></>} />
          <Route path="catalog" element={<LabCatalog />} />
          <Route path="login-history" element={<LoginHistoryPage />} />
          {/*
            AUT-01: demo stranica nacrta (samo lokalno stanje, ništa se ne čuva).
            Ruta postoji samo u razvojnom režimu, ne i u produkcionom buildu.
          */}
          {import.meta.env.DEV && <Route path="drafts" element={<DraftsPage />} />}
        </Route>
      </Route>
    </Routes>
  </AuthProvider>
}