import { useState } from 'react'
import {
  addMember,
  createGroup,
  isAccountId,
  listGroups,
  listMembers,
  removeMember,
} from '../../api/acc06'
import type { Acc06Error, Group, GroupMember, Send } from '../../api/acc06'
import { useTeam21Action } from '../../hooks/useTeam21Action'

type Props = {
  send: Send
  courseId: string
  courseArchived: boolean
}

type Status = { text: string; error: boolean } | null

/**
 * Teacher's group management for one course. The server allows it only to an active teacher of the
 * course and answers everyone else 404; hiding buttons here is convenience, not protection.
 */
export default function GroupManagement({ send, courseId, courseArchived }: Props) {
  const [groups, setGroups] = useState<Group[] | null>(null)
  const [groupId, setGroupId] = useState('')
  const [members, setMembers] = useState<GroupMember[] | null>(null)
  const [groupName, setGroupName] = useState('')
  const [studentId, setStudentId] = useState('')
  const [archived, setArchived] = useState(courseArchived)
  const [status, setStatus] = useState<Status>(null)
  // The groups on screen are earlier ones: the last read of them failed without taking away access
  const [groupsStale, setGroupsStale] = useState(false)
  const { busy, run } = useTeam21Action()

  const selectedGroup = groups?.find(group => group.id === groupId)
  const canEditGroup = !archived && selectedGroup?.status === 'Active' && members !== null
  const trimmedStudent = studentId.trim()

  // Shared reaction to a failed request: protected data goes away on 401/403/404
  function fail(error: Acc06Error) {
    setStatus({ text: error.message, error: true })

    if (error.reason === 'courseArchived') setArchived(true)
    if (error.reason === 'groupArchived') {
      setGroups(current => current?.map(group =>
        group.id === groupId ? { ...group, status: 'Archived' } : group) ?? null)
    }
    if (error.reason === 'memberNotFound') return

    // The change may or may not have happened, so the shown members are no longer known to be current.
    // They must be read again before the next change; nothing is sent again automatically.
    if (error.reason === 'unconfirmed') {
      setMembers(null)
      return
    }

    if (error.kind === 'unauthorized' || error.kind === 'forbidden' || error.kind === 'notFound') {
      setGroups(null)
      setGroupId('')
      setMembers(null)
    }
  }

  async function loadGroups() {
    setStatus(null)
    const outcome = await run(signal => listGroups(send, courseId, signal))
    if (!outcome) return
    if (!outcome.ok) {
      setGroupsStale(true)
      return fail(outcome.error)
    }

    setGroupsStale(false)
    setGroups(outcome.data)
    setGroupId('')
    setMembers(null)
    setStatus({ text: 'Grupe su učitane.', error: false })
  }

  async function selectGroup(id: string) {
    setGroupId(id)
    setMembers(null)
    setStudentId('')
    setStatus(null)
    if (!id) return

    const outcome = await run(signal => listMembers(send, courseId, id, signal))
    if (!outcome) return
    if (!outcome.ok) return fail(outcome.error)

    setMembers(outcome.data)
  }

  async function saveGroup() {
    const name = groupName.trim()
    if (archived || groups === null || !name) return

    setStatus(null)
    const outcome = await run(signal => createGroup(send, courseId, name, signal))
    if (!outcome) return
    if (!outcome.ok) {
      // The group may exist now: the list is read again before another group can be created
      if (outcome.error.reason === 'unconfirmed') {
        setGroups(null)
        setGroupId('')
      }
      return fail(outcome.error)
    }

    setGroups([...groups, outcome.data])
    setGroupName('')
    setGroupId(outcome.data.id)
    setMembers([])
    setStatus({ text: 'Grupa je kreirana.', error: false })
  }

  async function saveMember() {
    if (!canEditGroup || !isAccountId(trimmedStudent)) return

    const target = groupId
    setStatus(null)
    const outcome = await run(signal => addMember(send, courseId, target, trimmedStudent, signal))
    if (!outcome) return
    if (!outcome.ok) return fail(outcome.error)

    setMembers(current => [...(current ?? []), outcome.data])
    setStudentId('')
    setStatus({ text: 'Član je dodat.', error: false })
  }

  async function deleteMember(userId: string) {
    if (!canEditGroup) return

    const target = groupId
    setStatus(null)
    const outcome = await run(signal => removeMember(send, courseId, target, userId, signal))
    if (!outcome) return

    // Removed now or already removed by someone else: either way not a member any more
    if (outcome.ok || outcome.error.reason === 'memberNotFound') {
      setMembers(current => current?.filter(member => member.userId !== userId) ?? null)
    }
    if (!outcome.ok) return fail(outcome.error)

    setStatus({ text: 'Član je uklonjen.', error: false })
  }

  return (
    <>
      <fieldset className="work-panel" disabled={busy}>
        <legend>Grupe i članovi</legend>

        {archived && <p className="hint">Kurs je arhiviran: grupe i članovi se mogu samo pregledati.</p>}

        <button type="button" onClick={() => void loadGroups()}>
          Učitaj grupe
        </button>

        {groups?.length === 0 && <p className="hint">Kurs nema grupa.</p>}

        {groupsStale && groups !== null && (
          <p className="hint">Prikazane grupe su od ranije i nisu potvrđene. Učitaj grupe ponovo.</p>
        )}

        {!archived && groups !== null && (
          <form onSubmit={event => {
            event.preventDefault()
            void saveGroup()
          }}>
            <label>
              Naziv nove grupe
              <input
                required
                maxLength={100}
                value={groupName}
                onChange={event => setGroupName(event.target.value)}
              />
            </label>

            <button type="submit" disabled={!groupName.trim()}>
              Kreiraj grupu
            </button>
          </form>
        )}

        {groups && groups.length > 0 && (
          <label>
            Grupa
            <select value={groupId} onChange={event => void selectGroup(event.target.value)}>
              <option value="">Izaberi grupu</option>
              {groups.map(group => (
                <option key={group.id} value={group.id}>
                  {group.name} · {group.status === 'Archived' ? 'arhivirana' : 'aktivna'}
                </option>
              ))}
            </select>
          </label>
        )}

        {selectedGroup?.status === 'Archived' && (
          <p className="hint">Grupa je arhivirana: članovi se mogu samo pregledati.</p>
        )}

        {selectedGroup && members === null && !busy && (
          <button type="button" className="secondary" onClick={() => void selectGroup(groupId)}>
            Ponovo učitaj članove
          </button>
        )}

        {members?.length === 0 && <p className="hint">Grupa nema članova.</p>}

        {members && members.length > 0 && (
          <ul aria-label="Članovi grupe">
            {members.map(member => (
              <li key={member.id}>
                <div className="action-row">
                  <span className="hint">
                    Nalog <code>{member.userId}</code>
                  </span>

                  {canEditGroup && (
                    <button
                      type="button"
                      className="secondary"
                      aria-label={`Ukloni člana ${member.userId}`}
                      onClick={() => void deleteMember(member.userId)}
                    >
                      Ukloni
                    </button>
                  )}
                </div>
              </li>
            ))}
          </ul>
        )}

        {canEditGroup && (
          <form onSubmit={event => {
            event.preventDefault()
            void saveMember()
          }}>
            <label>
              ID naloga studenta
              <input
                value={studentId}
                inputMode="text"
                autoComplete="off"
                spellCheck={false}
                placeholder="00000000-0000-0000-0000-000000000000"
                aria-describedby="acc06-student-hint"
                onChange={event => setStudentId(event.target.value)}
              />
            </label>
            <p className="hint" id="acc06-student-hint">
              Spisak studenata kursa još nije dostupan kroz API. Server proverava da je nalog aktivan student kursa.
            </p>

            <button type="submit" disabled={!isAccountId(trimmedStudent)}>
              Dodaj člana
            </button>
          </form>
        )}
      </fieldset>

      <div className={`result${status?.error ? ' error' : ''}`} role="status" aria-live="polite">
        {busy ? 'Zahtev je u toku…' : status?.text}
      </div>
    </>
  )
}
