# Team 21 — KT2: ACC-01 i ACC-06 (Član 2)

Ova sekcija dokumentuje stanje ACC-01 i ACC-06 posle zadataka M2-01 do M2-09. Ne menja KT1 dokaze ni integracione dokumente Člana 1:

- [`../README.md`](../README.md)
- [`../acc-integration/`](../acc-integration/INTEGRATION_PLAN.md)
- [`../acc01-acc06-tests/`](../acc01-acc06-tests/PROJECT_COMPONENT.md)

Ti dokumenti ostaju istorijski dokaz KT1 i integracionog plana.

Zahtevi iz specifikacije (`docs/spec/PROJECT_SPECIFICATION_OIB.pdf`, §4.2 „Članstva, kursevi i ovlašćenja"):

- **ACC-01** Kreiranje i arhiviranje kursa. Arhiviranje sprečava nove upise, a ne briše istoriju.
- **ACC-06** Grupe i ograničena vidljivost po grupi. Članovi jedne grupe ne vide zatvorene materijale druge.
- Povezano: **ACC-05** (podrazumevano odbijanje), **SEC-01**, **SEC-03**, **SEC-05**, **OPS-01**, **OPS-02**, **OPS-05**, **OPS-07** (poglavlje 7) i **§8** (proverljivost i prihvatanje).

## Dokumenti

| Dokument | Sadržaj |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | Komponente, DFD sa granicama poverenja, matrica Subjekat–Akcija–Resurs |
| [TRACEABILITY.md](TRACEABILITY.md) | Zahtev → kontrola → test → provajder → rezultat → ograničenje |
| [RUNBOOK.md](RUNBOOK.md) | Postavka, pokretanje testova, demonstracija (pozitivni i negativni scenariji) |
| [HANDOFF.md](HANDOFF.md) | Blokeri, odgovorni timovi, potrebni ugovori, završni handoff Članu 1 |

## Oznake statusa

Svaka tvrdnja u ovim dokumentima nosi jednu od oznaka:

| Oznaka | Značenje |
|---|---|
| **IMPLEMENTIRANO** | Kod postoji na grani i koristi se. |
| **VERIFIKOVANO** | Pokriveno automatizovanim testom koji je stvarno izvršen; navodi se provajder (InMemory, SQLite ili PostgreSQL 17.12). |
| **TEST DOUBLE** | U testu se koristi zamena za modul drugog tima; ne dokazuje integraciju sa tim modulom. |
| **BLOKIRANO** | Zavisi od ugovora ili implementacije koja ne postoji; navodi se odgovorni tim. |

## Poslednji izvršeni rezultati (2026-11-30)

| Skup | Rezultat | Napomena |
|---|---|---|
| `Team21.Acc.Tests` sa PostgreSQL-om | **383 prošlo**, 0 palo, 0 preskočeno | privremeni `postgres:17-alpine` (17.12), vezan samo na loopback |
| `Team21.Acc.Tests` bez PostgreSQL-a | **355 prošlo**, 0 palo, 28 preskočeno | preskočeni su opt-in PostgreSQL testovi (`Category=PostgreSql`) |
| Frontend `npm test` | **326 prošlo**, 0 palo | Vitest + jsdom |
| Frontend `npm run build` | uspeo | `tsc --noEmit && vite build` |

Ovi rezultati **ne dokazuju**:
- punu usklađenost sa SEC zahtevima;
- usklađenost sa kriterijumima eliminacije (poseban dokument sa tim kriterijumima ne postoji u repozitorijumu);
- punu ASN/LAB integraciju;
- izvršavanje PostgreSQL testova u CI-u.

## Doprinos Člana 2 i istorija commit-ova

Svaki zadatak je na svojoj grani, napravljenoj od prethodnog zadatka (lanac), i push-ovan je bez force-a. Nijedna grana nije spojena.

| Zadatak | Commit | Grana | Sadržaj |
|---|---|---|---|
| M2-01 | `ac93192b` | `feature/acc06-m2-01-group-security` | Provera da članstvo pripada traženom kursu (`AddMemberAsync`); `IsDeleted` kao concurrency token za bezbedno istovremeno uklanjanje |
| M2-02 | `ced5274a` | `feature/acc06-m2-02-postgres-tests` | PostgreSQL testovi: migracija, filtrirani jedinstveni indeksi, stvarno zaključavanje reda, soft delete, ponovni ulazak |
| M2-03 | `6632ae07` | `feature/acc06-m2-03-asn-adapter` | `AssignmentGroupMembershipAdapter` (ASN-05 `IGroupMembership` → ACC-06), odbija nekanonske GUID-ove |
| M2-04 | — | `feature/acc06-m2-04-material-visibility` (lokalna, bez commit-a) | Istraga: upravljanje publikom materijala je **BLOKIRANO** (nema vlasnika priloga ni ugovora) |
| M2-05 | `1773220e` | `feature/acc06-m2-05-demo-isolation` | Demo seed samo uz Development **i** `Team21:DemoSeed:Enabled=true`; sužena obrada grešaka baze |
| M2-06 | `21fcecee` | `feature/acc06-m2-06-frontend` | ACC-06 frontend sa sesijom i CSRF tokenom, bez `X-Test-User` |
| M2-07 | `c25a5959` | `feature/acc01-m2-07-frontend` | ACC-01 frontend sa sesijom; zajednički Team 21 transport (`team21Http.ts`), mapiranje grešaka preko `Map` vezano za HTTP status |
| M2-08 | `93ff7c9b` | `feature/acc06-m2-08-http-tests` | ACC-06 HTTP bezbednosni testovi kroz pravi host (InMemory i PostgreSQL) |
| M2-09 | `e670c219` | `feature/acc06-m2-09-asn-lab-integration` | Integracija ASN-05 servisa sa ACC-06 adapterom i čitačem (InMemory i PostgreSQL) |
| M2-10 | — | `feature/acc-m2-10-documentation` | Ova dokumentacija |

Član 1 je vlasnik deljenog host-a (`Program.cs`, middleware), integracije Identity i Membership adaptera, centralnog audita, deljene PostgreSQL infrastrukture (M1-10) i CI-ja. Član 2 nije menjao nijedan od tih fajlova.
