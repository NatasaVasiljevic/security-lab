import { Navigate, useLocation, useNavigate, useParams, useSearchParams, Routes, Route } from 'react-router-dom'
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
import MyAssignmentsPage from './pages/MyAssignmentsPage'
import Acc06 from './components/acc06/Acc06'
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
import MfaEnrollmentPage from './pages/MfaEnrollmentPage'
import PrerequisitesPage from './pages/PrerequisitesPage'

type LoginRouteProps = {
  mfaPending: boolean
  setMfaPending: (pending: boolean) => void
  mfaEnrollmentRequired: boolean
  setMfaEnrollmentRequired: (required: boolean) => void
  mfaEnrolled: boolean
  setMfaEnrolled: (enrolled: boolean) => void
  verifying: boolean
  setVerifying: (verifying: boolean) => void
  signInError: string
  setSignInError: (error: string) => void
  mfaError: string
  setMfaError: (error: string) => void
  signInCompleting: boolean
  setSignInCompleting: (completing: boolean) => void
}

function LoginRoute({
  mfaPending,
  setMfaPending,
  mfaEnrollmentRequired,
  setMfaEnrollmentRequired,
  mfaEnrolled,
  setMfaEnrolled,
  verifying,
  setVerifying,
  signInError,
  setSignInError,
  mfaError,
  setMfaError,
  signInCompleting,
  setSignInCompleting
}: LoginRouteProps) {
  const navigate = useNavigate()
  const location = useLocation()
  const { isAuthenticated, isLoading, sessionExpired, refreshUser, logout } = useAuth()
  const [restarting, setRestarting] = useState(false)
  const restartInFlight = useRef(false)
  const isMounted = useRef(false)
  const requestedPath: unknown = location.state?.from
  const redirectTo = typeof requestedPath === 'string'
    && requestedPath.startsWith('/')
    && !requestedPath.startsWith('//')
    ? requestedPath
    : '/access-demo'

  useEffect(() => {
    isMounted.current = true
    return () => { isMounted.current = false }
  }, [])

  const completeSignIn = async () => {
    if (isMounted.current) setSignInError('')
    setSignInCompleting(true)
    try {
      const result = await refreshUser()
      if (!result.ok) {
        setMfaPending(false)
        setMfaEnrollmentRequired(false)
        setMfaError('')
        setSignInError('Login succeeded, but the session could not be verified. Please try again.')
        return
      }
      setMfaPending(false)
      setMfaEnrollmentRequired(false)
      setMfaEnrolled(false)
      setMfaError('')
      if (!isMounted.current) return
      navigate(redirectTo)
    } finally {
      setSignInCompleting(false)
    }
  }

  if (isLoading) return <p role="status">Checking session…</p>
  if (signInCompleting && !mfaPending) return <p role="status">Completing sign-in…</p>
  if (isAuthenticated && !signInCompleting) return <Navigate to={redirectTo} replace />

  return <>
    <LoginPage
      mfaPending={mfaPending}
      mfaEnrollmentRequired={mfaEnrollmentRequired}
      mfaEnrolled={mfaEnrolled}
      sessionExpired={sessionExpired}
      signInError={signInError}
      restarting={restarting}
      verifying={verifying}
      onVerifyingChange={setVerifying}
      onLoginAttempt={() => {
        setSignInError('')
        setMfaError('')
      }}
      onMfaAttempt={() => {
        setSignInError('')
        setMfaError('')
      }}
      mfaError={mfaError}
      onMfaErrorChange={setMfaError}
      onSessionExpired={() => {
        setMfaPending(false)
        setMfaEnrollmentRequired(false)
        setMfaEnrolled(false)
        setMfaError('')
        setSignInError('Your sign-in has expired. Please sign in again.')
      }}
      onMfaRequired={(enrolled = false) => {
        setSignInError('')
        setMfaError('')
        setMfaEnrollmentRequired(false)
        setMfaPending(true)
        setMfaEnrolled(enrolled)
      }}
      onMfaEnrollmentRequired={() => {
        setSignInError('')
        setMfaError('')
        setMfaPending(false)
        setMfaEnrollmentRequired(true)
        setMfaEnrolled(false)
      }}
      onRestart={async () => {
        if (restartInFlight.current) return
        restartInFlight.current = true
        setRestarting(true)
        setSignInError('')
        setMfaError('')
        setMfaEnrolled(false)
        try {
          const result = await logout()
          if (!result.ok) {
            setSignInError('Could not end the previous sign-in. Please try again.')
          }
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

type RevisionTab = 'pending' | 'mine'

// REV-05 revision review screens; the session cookie authenticates their API calls.
// Svaka revizija ima svoju stranicu /revisions/:revisionId, pa se odluka donosi direktno sa nje.
function RevisionsSection() {
  const [params, setParams] = useSearchParams()
  const navigate = useNavigate()
  const tab: RevisionTab = params.get('tab') === 'mine' ? 'mine' : 'pending'
  const open = (id: string) =>
    navigate(`/revisions/${encodeURIComponent(id)}`, { state: { from: `/access-demo?tab=${tab}` } })

  return <div className="rev-page">
    <header className="rev-hero">
      <p className="rev-eyebrow">REV-05 · Pregled izmena</p>
      <h2 className="rev-hero-title">Izmene laboratorijskih vežbi</h2>
      <p className="rev-hero-text">Pregledajte predate izmene i odobrite ih ili vratite autoru sa obrazloženjem.</p>
    </header>
    <nav className="rev-tabs" aria-label="Revizije">
      <button type="button" className={tab === 'pending' ? 'rev-tab is-active' : 'rev-tab'} aria-pressed={tab === 'pending'} onClick={() => setParams({ tab: 'pending' })}>Na čekanju</button>
      <button type="button" className={tab === 'mine' ? 'rev-tab is-active' : 'rev-tab'} aria-pressed={tab === 'mine'} onClick={() => setParams({ tab: 'mine' })}>Moje revizije</button>
    </nav>

    {tab === 'pending'
        ? <RevisionListPage
            key="pending"
            title="Revizije na čekanju"
            description="Revizije predate na pregled u kursevima u kojima imate pravo pregleda. Sopstvenu reviziju ne možete sami da odobrite kada politika kursa zahteva drugog odobravaoca."
            emptyText="Nema revizija koje čekaju pregled."
            load={getPendingReviews}
            onOpen={open}
          />
        : <RevisionListPage
            key="mine"
            title="Moje revizije"
            description="Nacrti i revizije koje ste predali na pregled."
            emptyText="Nemate nacrta ni revizija na pregledu."
            load={getMyRevisions}
            onOpen={open}
          />}
  </div>
}

// REV-05: stranica jedne revizije. "Nazad" vodi na listu sa koje je otvorena (samo lokalne putanje).
function RevisionRoute() {
  const { revisionId = '' } = useParams()
  const navigate = useNavigate()
  const location = useLocation()
  const from: unknown = location.state?.from
  const back = typeof from === 'string' && from.startsWith('/') && !from.startsWith('//') ? from : '/access-demo'

    return <div className="rev-page">
    <RevisionDetailPage key={revisionId} revisionId={revisionId} onBack={() => navigate(back)} />
  </div>
}

export default function App() {
  const [mfaPending, setMfaPending] = useState(false)
  const [mfaEnrollmentRequired, setMfaEnrollmentRequired] = useState(false)
  const [mfaEnrolled, setMfaEnrolled] = useState(false)
  const [verifying, setVerifying] = useState(false)
  const [signInError, setSignInError] = useState('')
  const [mfaError, setMfaError] = useState('')
  const [signInCompleting, setSignInCompleting] = useState(false)

  return <AuthProvider>
    <Routes>
      <Route element={<AppShell />}>
        <Route index element={<>
          <LandingPage />
          <HealthStatus />

          <CourseworkKt1 />
          <LabsSection />
          <CoursesPage />
          <Acc06 />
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
            mfaEnrolled={mfaEnrolled}
            setMfaEnrolled={setMfaEnrolled}
            verifying={verifying}
            setVerifying={setVerifying}
            signInError={signInError}
            setSignInError={setSignInError}
            mfaError={mfaError}
            setMfaError={setMfaError}
            signInCompleting={signInCompleting}
            setSignInCompleting={setSignInCompleting}
          />
        } />
        <Route element={<ProtectedRoute />}>
          <Route path="laboratories/:laboratoryId/competencies" element={<CompetenciesPage />} />
          <Route
            path="laboratories/:laboratoryId/prerequisites/edit"
            element={<PrerequisitesPage />}
          />
          <Route path="account/sessions" element={<SessionsPage />} />
          <Route path="account/mfa" element={<MfaEnrollmentPage />} />
          <Route path="access-demo" element={<><ProtectedApp /><RevisionsSection /></>} />
          <Route path="revisions/:revisionId" element={<RevisionRoute />} />
          <Route path="catalog" element={<LabCatalog />} />
          <Route path="login-history" element={<LoginHistoryPage />} />
          {/*
            AUT-01: demo stranica nacrta (samo lokalno stanje, ništa se ne čuva).
            Ruta postoji samo u razvojnom režimu, ne i u produkcionom buildu.
          */}
          {import.meta.env.DEV && <Route path="drafts" element={<DraftsPage />} />}
          {/* ASN-02 (team 16) */}
          <Route path="my-assignments" element={<MyAssignmentsPage />} />
        </Route>
      </Route>
    </Routes>
  </AuthProvider>
}