import { useState } from 'react'
import TestUserPicker, { TEST_USERS } from './TestUserPicker'
import CreateLabForm from './CreateLabForm'
import RenameLabForm from './RenameLabForm'
import LabView from './LabView'
import { EditTaskForm } from './EditTaskForm'
import TranslationForm from './TranslationForm'
import LabSearch from './LabSearch'
import { USE_FAKE_LAB_CONTENT } from '../../api/labs'
import './labs.css'

// FAKE delovi (test korisnik, lažni sadržaj) postoje samo u razvoju ili kad je fake izričito uključen.
const SHOWS_FAKE_PARTS = import.meta.env.DEV || USE_FAKE_LAB_CONTENT

// LAB-01 + LAB-07 (tim 14): sekcija samo slaže panele; svaki panel radi jednu stvar
// i zove server preko svog API modula. Sva prava i validaciju proverava server.
export default function LabsSection() {
  const [userKey, setUserKey] = useState('none')
  const [taskId, setTaskId] = useState('')
  const user = TEST_USERS.find(u => u.value === userKey)?.user ?? null

  return (
    <section className="labs" aria-labelledby="labs-heading">
      <div className="labs-heading">
        <div>
          <p className="eyebrow">LAB-01 + LAB-07 · tim 14</p>
          <h2 id="labs-heading">Laboratorije i jezičke verzije</h2>
        </div>
        <span className="labs-badge">KT2</span>
      </div>
      <p className="labs-notice">
        Frontend samo pomaže korisniku: sva prava i validaciju proverava server.
        {SHOWS_FAKE_PARTS && (
          <> Delovi označeni oznakom <span className="badge-fake">FAKE</span> služe samo za razvoj i probu bez servera.</>
        )}
      </p>
      {import.meta.env.DEV && <TestUserPicker value={userKey} onChange={setUserKey} />}
      <div className="labs-grid">
        <div className="labs-panel"><CreateLabForm user={user} /></div>
        <div className="labs-panel"><RenameLabForm user={user} /></div>
        <div className="labs-panel"><LabView user={user} /></div>
        <div className="labs-panel"><TranslationForm /></div>
        <div className="labs-panel labs-panel-wide"><LabSearch user={user} /></div>
      </div>

      <div className="labs-panel" style={{ marginTop: '1rem' }}>
        <div className="labs-panel-head">
          <h3 id="aut-task-heading">AUT-01 · Uređivanje zadatka</h3>
          <span className="labs-tag">Task</span>
        </div>

        <div className="labs-field" style={{ marginTop: '0.75rem' }}>
          <label htmlFor="aut-task-id">ID zadatka</label>
          <input
            id="aut-task-id"
            type="text"
            value={taskId}
            onChange={e => setTaskId(e.target.value.trim())}
            spellCheck={false}
            autoComplete="off"
          />
        </div>

        {taskId ? <EditTaskForm taskId={taskId} /> : <p className="hint">Unesite ID nacrta da biste otvorili uređivanje.</p>}
      </div>
    </section>
  )
}
