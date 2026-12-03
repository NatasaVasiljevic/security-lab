# Team 21 — KT2: ACC-01 i ACC-06 (Član 2)

Ova sekcija dokumentuje stanje ACC-01 i ACC-06 posle zadataka M2-01 do M2-10, završnih ispravki (T1, RP-03, L4, T3, T4), M2-04-FINAL i završnih zadataka BL-INT-01-M2, BL-M2-01, BL-M2-04, BL-EXT-01 i BL-SH-01-M2 (atomske grupne izmene sa transakcionim auditom). Ne menja KT1 dokaze ni integracione dokumente Člana 1:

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
| [AI_USAGE.md](AI_USAGE.md) | Upotreba AI alata (pravilo 10.1): alati, način provere, ograničenja, odgovornost studenta |

## Oznake statusa

Svaka tvrdnja u ovim dokumentima nosi jednu od oznaka:

| Oznaka | Značenje |
|---|---|
| **IMPLEMENTIRANO** | Kod postoji na grani i koristi se. |
| **VERIFIKOVANO** | Pokriveno automatizovanim testom koji je stvarno izvršen; navodi se provajder (InMemory, SQLite ili PostgreSQL 17.12). |
| **TEST DOUBLE** | U testu se koristi zamena za modul drugog tima; ne dokazuje integraciju sa tim modulom. |
| **BLOKIRANO** | Zavisi od ugovora ili implementacije koja ne postoji; navodi se odgovorni tim. |

## Rezultati na zajedničkoj osnovi `71e54728` (prijavio Član 1)

Zajednička osnova je `feature/team21-bl-sh-01-verified` @ `71e54728e14adfb771ffa941a44f19cb9ee6295c`. Član 1 ju je formalno potvrdio. Ona sadrži `1357fef7`, M1 ispravku fixture-a `SessionCurrentActorHostIntegrationTests` i ažuriran inventar runner-a. Prema izveštaju Člana 1, BL-SH-01 integracija i transakcioni audit grupa su provereni na njoj.

Rezultate ispod je **izvršio i prijavio Član 1**. Član 2 ih nije sam izvršio ni ponovio, a TRX izveštaji još nisu dostavljeni. Svaki red je zasebno izvršavanje, pa se redovi ne sabiraju.

| Skup (na `71e54728`) | Prošlo | Palo | Preskočeno |
|---|---:|---:|---:|
| Runner `scripts/test-team21-postgres.ps1`, profil Course | 12 | 0 | 0 |
| Runner, Identity | 2 | 0 | 0 |
| Runner, Acc06 | 63 | 0 | 0 |
| Runner, LeastPrivilegeAudit | 4 | 0 | 0 |
| Runner, DevelopmentMembership | 1 | 0 | 0 |
| Runner, GroupAudit | 1 | 0 | 0 |
| Runner, EnrollmentLock | 21 | 0 | 0 |
| **Runner `All`** (Windows) | **104** | 0 | 0 |
| Host testovi | 36 | 0 | — |
| Backend bez PostgreSQL konfiguracije | 542 | 0 | 81 (očekivano preskočeni) |
| Release build | 0 grešaka, 19 upozorenja | | |

- Ranije pali M1 test `ValidatedTeacherReachesRealServiceAndSuppliesCreatedBy` je, prema Članu 1, rešen.
- Frontend posle zajedničke integracije **nije ponovo pokretan**; važi istorijski rezultat ispod.
- Runner je proveren samo na Windows-u. Linux i CI izvršavanje nisu urađeni (HANDOFF B9).
- Ovo nisu svi testovi cele aplikacije.

## Poslednji izmereni rezultati (istorijski, commit `1357fef7`)

Izmereno 2026-12-02 na kodu commit-a `1357fef7` (`fix/team21-m2-sh-01`, roditelj `4cdc024f` = M1 osnova `feature/team21-bl-sh-01`). Ove rezultate je izvršio Član 2. Oni ostaju istorijski dokaz za transakcione `GroupService` testove, najmanja prava, negativne kontrole, simulirane nepotvrđene COMMIT ishode, frontend i `Platform.Tests`.

| Skup (na `1357fef7`) | Rezultat | Napomena |
|---|---|---|
| `Team21.Acc.Tests` sa PostgreSQL-om | 623 otkrivena: **618 prošlo, 1 palo, 4 preskočeno** | privremeni `postgres:17-alpine`, samo loopback. Pad je bio M1 test `SessionCurrentActorHostIntegrationTests.ValidatedTeacherReachesRealServiceAndSuppliesCreatedBy` (InMemory skladište grupa ne podržava transakciju); Član 1 ga je ispravio na `71e54728` (rezultat gore). Preskočena 4 su testovi najmanjih prava, kojima trebaju posebne uloge |
| Najmanja prava (`Category=LeastPrivilegeAuditPostgreSql`), posebno izvršavanje | **4/4** | runtime uloga sa i bez `INSERT` na `audit.audit_events` |
| `Team21.Acc.Tests` bez PostgreSQL-a | **541 prošlo, 1 palo (isti M1 test), 81 preskočeno** | preskočeni su opt-in PostgreSQL testovi |
| `Platform.Tests`, Team 21 filter, sa PostgreSQL-om | **64/64** | |
| Release build `Team21.Acc.slnx` i `Platform.Api` | uspeo, 0 grešaka | broj upozorenja isti kao na osnovi (5 i 19) |
| Frontend `npm test` / `npm run build` | **638 prošlo (50 fajlova)** / uspeo | lokalno Node 24.14; CI koristi Node 22 |
| Negativne kontrole (BL-SH-01-M2) | 5/5 otkriveno | privremeno pokvaren `GroupService` (commit bez audita, audit posle commit-a, tracker, nepotvrđen ishod, redosled); fajl posle vraćen (isti heš) |

Ovi rezultati **ne dokazuju**:
- punu usklađenost sa SEC zahtevima;
- usklađenost sa kriterijumima eliminacije;
- punu ASN/LAB integraciju ni zaštitu stvarnog sadržaja;
- izvršavanje Team 21 testova u CI-u ni na Linux-u;
- pokretanje iz čistog okruženja ni ručnu proveru u pregledaču sa pravom prijavom.

Servisni testovi (`GroupService*Tests`, ASN IN01–IN09) nisu HTTP end-to-end. Automatizovani HTTP testovi (`GroupHttpSecurityTests`, `AttachmentVisibilityHttpTests`) idu kroz pravi `Platform.Api` host (`WebApplicationFactory`) sa sesijom i CSRF-om, ali nisu ručna provera u pregledaču.

Raniji dokazi (zamenjeni): 2026-12-01 na `integration/team21-m2-consolidated` 449 / 399 + 50 / frontend 428; 2026-11-30 390 / 359 + 31 / 359.

## M2-04-FINAL: vidljivost priloga

**Pojašnjenje asistenta** (citat): „ako ste svoj deo kompletno uradili i ima ispravnu logiku, druge medjuzavisnmoti mozete da mockujete, ako tim od kojeg zavisite u medjuvremenu uradi potrebno je da implementirate to u suprotnom ostaje mock".

AUT-05 („Kontrolisano dodavanje priloga") i AUT-10 („Evidencija referenci na nastavničke priloge") nemaju dodeljen tim u zvaničnoj tabeli zadataka; to je potvrđeno i u issue-u #320 (komentar 7289483895). Zato je modul priloga u testovima **TEST DOUBLE**, a ACC-06 logika je prava. Pravila polaganja (§2.5) dozvoljavaju privremenu zamenu za komponentu drugog tima, ali ona ne sme da prikriva nedovršenu sopstvenu funkcionalnost; ovde zamenjuje samo tuđu, nepostojeću komponentu.

| Šta | Status | Dokaz |
|---|---|---|
| ACC-06 odluka za reference priloga (`MaterialType.Attachment`): član dozvoljene grupe, druga grupa, bez grupe, ceo kurs, drugi kurs, direktan pristup i lista, uklanjanje iz grupe, blokiran nalog, arhiviran kurs, nepoznat prilog, ista oznaka kao zadatak, otkaz izvora članstva | **VERIFIKOVANO** (automatizovani HTTP kroz pravi host; SQLite i PostgreSQL 17.12) | `Api/AttachmentVisibilityHttpTests.cs` (AT01–AT11) |
| Otkaz zavisnosti: tehnička greška pojedinačnog čitača (`DbException`, `TimeoutException`, `HttpRequestException`, otkazivanje koje pozivalac nije tražio, ili izuzetak koji neku od njih obavija) daje `Error.Internal` „Material visibility is temporarily unavailable." (ProblemDetails 500), nikad dozvolu ni praznu listu; loguje se samo tip izuzetka i korelacija. Tehnička greška audita odbijanja ne menja odluku: ostaje 404, a izgubljen audit zapis se loguje kao greška. Programerski defekt i otkazivanje pozivaoca se propagiraju | **IMPLEMENTIRANO**, **VERIFIKOVANO** | `MaterialVisibilityService` (obrada na svakom pozivu čitača i audita); `Groups/MaterialVisibilityDependencyFailureTests.cs` (D01–D08), AT11, B06 |
| Granica ka sadržaju: vlasnik priloga čita bajtove tek posle `CanAccessAsync` | **TEST DOUBLE** (`TestOnlyAttachmentContentProvider`, samo u test projektu) | `Groups/AttachmentContentBoundaryTests.cs` (B01–B06) |
| Isporuka stvarnog sadržaja priloga, upload, tip i veličina (AUT-05), vlasnik i status priloga (AUT-10) | **BLOKIRANO** (nema tima) | [HANDOFF.md](HANDOFF.md) B4 |
| Upravljanje publikom priloga kroz API (dodela grupi) | **BLOKIRANO** (nema ugovora prilog → kurs ni Access akcije) | [HANDOFF.md](HANDOFF.md) B4 |

Ništa od ovoga nije produkciona lažna implementacija ni integracija sa AUT-om: nijedan novi servis nije registrovan u aplikaciji, a autorizacija nije zaobiđena. Jedina produkciona izmena je obrada otkaza zavisnosti u `MaterialVisibilityService`, ograničena na granice čitača i audita. Ako vlasnik priloga isporuči modul, Team 21 je dužan da ga poveže (vidi HANDOFF §3).

## Doprinos Člana 2 i istorija commit-ova

Svaki zadatak M2-01 do M2-10 je na svojoj grani, napravljenoj od prethodne (lanac). Završne ispravke su na `feature/acc-m2-final-fixes`, napravljenoj od `d2b45b79`; konsolidacija sa ACC-01 i ACC-06 frontend PR-ovima je u nju spojena kroz PR #384. Završni BL zadaci su na `fix/team21-m2-final` (`4e5f0b79`, od M1 integracije `6d97bdcd`) i `fix/team21-m2-sh-01` (`1357fef7`, od M1 osnove `4cdc024f`). Sve je push-ovano bez force-a; zajedničke integracione grane pravi Član 1. Ništa od toga još nije u `main`-u.

Svi M2 commit-ovi imaju autora `Predrag Radanovic` (GitHub `Invincible-pedkeee`) i trailer `Co-Authored-By: Claude Opus 5.5` (vidi [AI_USAGE.md](AI_USAGE.md)).

| Zadatak | Commit | Grana | Sadržaj |
|---|---|---|---|
| M2-01 | `ac93192b` | `feature/acc06-m2-01-group-security` | Provera da članstvo pripada traženom kursu (`AddMemberAsync`); `IsDeleted` kao concurrency token za bezbedno istovremeno uklanjanje |
| M2-02 | `ced5274a` | `feature/acc06-m2-02-postgres-tests` | PostgreSQL testovi: migracija, filtrirani jedinstveni indeksi, stvarno zaključavanje reda, soft delete, ponovni ulazak |
| M2-03 | `6632ae07` | `feature/acc06-m2-03-asn-adapter` | `AssignmentGroupMembershipAdapter` (ASN-05 `IGroupMembership` → ACC-06), odbija nekanonske GUID-ove |
| M2-04 | — | `feature/acc06-m2-04-material-visibility` (lokalna, bez commit-a) | Istraga: upravljanje publikom materijala je **BLOKIRANO** (nema vlasnika priloga ni ugovora) |
| M2-04-FINAL | `19a80f43` | `feature/acc06-m2-04-attachment-visibility` | Fail-closed obrada otkaza čitača u `MaterialVisibilityService`; vidljivost **referenci** priloga verifikovana testovima; modul priloga je TEST DOUBLE (vidi [M2-04-FINAL](#m2-04-final-vidljivost-priloga)) |
| M2-05 | `1773220e` | `feature/acc06-m2-05-demo-isolation` | Demo seed samo uz Development **i** `Team21:DemoSeed:Enabled=true`; sužena obrada grešaka baze |
| M2-06 | `21fcecee` | `feature/acc06-m2-06-frontend` | ACC-06 frontend sa sesijom i CSRF tokenom, bez `X-Test-User` |
| M2-07 | `c25a5959` | `feature/acc01-m2-07-frontend` | ACC-01 frontend sa sesijom; zajednički Team 21 transport (`team21Http.ts`), mapiranje grešaka preko `Map` vezano za HTTP status |
| M2-08 | `93ff7c9b` | `feature/acc06-m2-08-http-tests` | ACC-06 HTTP bezbednosni testovi kroz pravi host (InMemory i PostgreSQL) |
| M2-09 | `e670c219` | `feature/acc06-m2-09-asn-lab-integration` | Integracija ASN-05 servisa sa ACC-06 adapterom i čitačem (InMemory i PostgreSQL) |
| M2-10 | `d2b45b79` | `feature/acc-m2-10-documentation` | KT2 dokumentacija (ovaj folder) |
| T1 | `649d7671` | `feature/acc-m2-final-fixes` | `CoursesPage`: detalji i dijalog prate listu sa servera; 401/403 brišu sve; posle gubitka pristupa poruka ne sadrži naziv kursa |
| RP-03 | `51996c97` | `feature/acc-m2-final-fixes` | Frontend Result Pattern: `Team21Result<T>`, nijedan `throw` u Team 21 modulima |
| L4 | `f3e17e4c` | `feature/acc-m2-final-fixes` | HTTP testovi: asistent (i sa `CanReview`) ne upravlja grupama; pravo pregleda ostaje |
| T3 | `95e5c83d` | `feature/acc-m2-final-fixes` | Snapshot modela grupa sadrži concurrency token za `GroupMember.IsDeleted`; test poredi snapshot sa modelom |
| T4 | — (provera) | `feature/acc-m2-final-fixes` | Potvrđeno bez izmene koda: demo publike ne utiču na ASN odluke |
| DOC | `75656269` | `feature/acc-m2-final-fixes` | Konsolidacija M2 dokumentacije sa ACC-01 i ACC-06 frontend PR-ovima |
| BL-INT-01-M2 | `a12a38b9` | `fix/team21-m2-final` | HTTP fixture-i usklađeni sa politikom neaktivnosti sesije (sesija sa nedavnom aktivnošću), bez slabljenja provera |
| BL-M2-01 | `ed49b356` | `fix/team21-m2-final` | `GroupService`: tehnički otkaz zavisnosti i baze → `Error.Unavailable` (503) sa fiksnom porukom; otkazivanje pozivaoca i programerski defekt se propagiraju |
| BL-M2-04 | `5ad4e5b3` | `fix/team21-m2-final` | Frontend: obavezna validacija oblika odgovora, posebne poruke za 503 i `unconfirmed`, `Team21ErrorBoundary`, oznake zastarelih podataka |
| BL-EXT-01 | `4e5f0b79` | `fix/team21-m2-final` | Test IN09: direktan pristup zadatku po ID-ju prati članstvo u grupi (servisni nivo); ispravljen komentar adaptera |
| BL-SH-01-M2 | `1357fef7` | `fix/team21-m2-sh-01` (od `4cdc024f`) | Atomske grupne izmene: izmena i centralni audit u istoj transakciji, commit tek posle potvrđenog upisa, nepotvrđen commit → 503 bez automatskog ponavljanja |

Član 1 je vlasnik deljenog host-a (`Program.cs`, middleware), Identity i Membership adaptera, centralnog audit adaptera (`TransactionalGroupAudit`, `TransactionalCourseAudit`), deljene PostgreSQL infrastrukture i runner-a (`scripts/test-team21-postgres.ps1`) i CI-ja. Član 2 nije menjao nijedan od tih fajlova; u BL-SH-01-M2 `GroupService` koristi M1 ugovor `IGroupMutationAudit` bez izmene ugovora.

Upotreba AI alata je opisana u [AI_USAGE.md](AI_USAGE.md).
