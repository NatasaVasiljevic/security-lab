import type { TestUser } from '../../api/labs'

// Pomoćni alat za razvoj i testove. Podrazumevano ("Bez test korisnika") ništa ne šalje, pa svi
// LAB pozivi koriste pravu prijavu (kolačić sesije, IDN). Izabran test korisnik šalje X-Test-User,
// koji server prihvata samo u razvoju kad ga izričito uključi (posle prave sesije za LAB-01:
// Laboratories:UseTestIdentity=true). Pravo i identitet uvek određuje server.
export const TEST_USERS: { value: string; label: string; user: TestUser }[] = [
  { value: 'none', label: 'Bez test korisnika (prava prijava)', user: null },
  { value: 'student', label: 'ana – Student', user: { id: '22222222-2222-2222-2222-222222222222', role: 'Student' } },
  { value: 'teacher', label: 'marko – Nastavnik', user: { id: '11111111-1111-1111-1111-111111111111', role: 'Teacher' } },
]

interface Props {
  value: string
  onChange: (value: string) => void
}

export default function TestUserPicker({ value, onChange }: Props) {
  const current = TEST_USERS.find(u => u.value === value)
  return (
    <fieldset className="labs-session">
      <legend>Test korisnik za razvoj <span className="badge-fake">FAKE</span></legend>
      <div className="labs-session-row">
        <div className="labs-field">
          <label htmlFor="labs-test-user">Test korisnik</label>
          <select
            id="labs-test-user"
            value={value}
            onChange={e => onChange(e.target.value)}
            aria-describedby="labs-test-user-hint"
          >
            {TEST_USERS.map(u => <option key={u.value} value={u.value}>{u.label}</option>)}
          </select>
        </div>
        <p className="labs-session-current">
          Trenutno: <strong>{current?.user ? current.label : 'prava prijava'}</strong>
        </p>
      </div>
      <p id="labs-test-user-hint" className="hint">
        Pomoćni alat samo za razvoj. Podrazumevano se koristi prava prijava. Izabran test korisnik šalje X-Test-User, koji server uzima u obzir samo kad je to u razvoju izričito uključeno (automatski testovi); inače se prijavite. U FAKE režimu možete pregledati probni sadržaj bez prijave. Za dodavanje prevoda uvek su potrebni prijava i veza sa serverom.
      </p>
    </fieldset>
  )
}
