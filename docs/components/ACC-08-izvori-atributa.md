# ACC-08-11 — Izvori atributa resursa i članstva

| Stavka | Vrednost |
|---|---|
| Tim | Tim 3 |
| Zahtev | ACC-08 (US ACC-08-11, adapteri izvora atributa) |
| Status | ACC-02 čitač spojen; Development izvori ostaju za module čiji stvarni adapteri još nisu dostupni |
| Projekat | `backend/Platform.Access` |
| Student | PR 1/2023 Živanović Jovana |
| Datum | 25. 11. 2026. |

Komponenta autorizacije opisana je u [ACC-05-ACC-08.md](ACC-05-ACC-08.md). Ovaj dokument opisuje samo izvore činjenica koje ACC-08 politike čitaju.

## 1. Svrha

Politike ACC-08 odlučuju na osnovu činjenica koje modul Access ne poseduje: ko je upisan na kurs, čiji je pokušaj, u kom je stanju resurs, da li je rok istekao. Dokument navodi svaku takvu činjenicu, njen pravi izvor i vlasnika, stanje izvora i šta se koristi dok pravi izvor ne postoji.

```mermaid
flowchart LR
  subgraph Izvori["Izvori van modula Access"]
    A["Članstvo: ACC-02, ACC-07"]
    B["Status kursa: Team21 (povezan)"]
    C["Dodele i rok: Tim 15"]
    D["Laboratorije: Laboratories"]
    E["Pokušaji: ATT, ne postoji"]
  end
  subgraph Access["Platform.Access"]
    R["IMembershipReader i IResourceAttributeResolver"]
    G["OwnershipScopeGuard i politike"]
  end
  S["Development seed, samo uz flag"]
  A -.->|kad stigne| R
  B -->|za attempt.create| R
  C -.->|kad stigne| R
  D -.->|kad stigne| R
  E -.->|kad stigne| R
  S -->|Development| R
  R -->|snapshot| G
  G -->|Permit ili Deny| O["Odluka o pristupu"]
```

Isprekidane linije označavaju izvore koji još nisu dostupni. Status kursa je povezan za `attempt.create`; drugi nedostupni izvori ostaju pokriveni seed-om samo u `Development`.

## 2. Pravila koja važe za sve izvore

- Činjenica koja nedostaje je `AttributeValue.Missing`, a ishod je `Deny`. Nikad se ne pretpostavlja `false`, nula ili prazan tekst.
- Adapteri samo čitaju, i to kroz javne ugovore drugih modula. Tuđi moduli se ne menjaju.
- Probni (seed) podaci postoje samo u `Development` i samo uz izričit flag. U `Production` ostaju prazni odgovarači (`EmptyMembershipReader`, `EmptyResourceDescriptorResolver`), bez izvora atributa, pa kursne akcije daju `Deny`.
- Vreme dolazi samo sa servera (`TimeProvider`), nikad iz zahteva.

## 3. Popis izvora

| # | Činjenica | Gde se traži (ugovor) | Pravi izvor (vlasnik) | Stanje | Dok ne stigne |
|---|---|---|---|---|---|
| S1 | Članstvo u kursu (uloga, status) | `IMembershipReader.GetAsync(accountId, courseId)` | `StoreMembershipReader` u `Platform.Membership` (tim ACC-02) | Implementiran i spojen kroz PR #172. `AddMembership(...)` se poziva pre `AddAccessControl()`. Van Development-a registruje se `StoreMembershipReader`; čita članstvo iz baze bez keša i vraća ga samo za `Active`. Za `Left`, `Suspended` i neupisanog korisnika vraća `null`; greška baze propagira izuzetak, a ishod ostaje Deny. | Seed (`InMemoryMembershipReader`) |
| S2 | Delegirane radnje saradnika | `CourseMembership.DelegatedActions` | Tim ACC-07 (`CourseDelegation`, grane `acc07/zadatak-*`) | Implementacija je u izradi i spaja se posle ACC-02. `StoreMembershipReader` vraća samo važeće i neopozvane delegacije po serverskom vremenu, bez keša. U `CourseMembership.DelegatedActions` se pune: `lab.read`, `attempt.read.course`, `attempt.review`, `audit.events.read`; ostale uloge imaju prazan skup. Rok potvrđen 01.12.2026. | Prazan skup: saradnik dobija `Deny` |
| S3 | Kurs kome resurs pripada | `ResourceDescriptor.CourseId` (`IResourceAttributeResolver`); za kapiju G6 i `IResourceDescriptorResolver` | laboratory: `LabRevision.CourseId` (Laboratories); assignment: `Assignment.CourseId` (Tim 15); attempt: nema modula | Neutralan metod čitanja laboratorije po ID-u nije potvrđen. Dodele nemaju produkcionu implementaciju `IAssignmentRepository`. | Seed |
| S4 | Vlasnik resursa | `ResourceDescriptor.OwnerId`; za kapiju G6 i `IResourceOwnershipResolver` | attempt: ATT modul (ne postoji). KT1 `AttemptSnapshot.OwnerId` je samo Development simulator. | Nema produkcionog izvora | Seed |
| S5 | Status kursa | atribut `CourseStatus` | Tim 21 / ACC-01, `ICourseStateReader` | Neutralni scoped čitač vraća `Active`, `Archived` ili `null`. API adapter ga razrešava unutar scope-a i mapira stanje u Access atribut za `attempt.create`, koristeći `CourseId` iz resursnog deskriptora. Nepostojeći kurs ostaje `Missing`; greška izvora propagira se kao dependency failure i ne daje dozvolu. | `Missing` → `Deny` (ili Development seed) |
| S6 | Dostupnost dodele i rok | atributi `Availability`, `DueAtUtc`, `AvailableFromUtc`, `AllowStartAfterDeadline` | Tim 15, `Assignment.GetAvailability(now, individualDue)` | Metod postoji u domenu. Tim 15 predlaže uključiv rok (`now <= EffectiveDueAtUtc`); konačna potvrda asistenta i razjasnjenje da li pravilo važi i za predaju su otvoreni. Produkciona implementacija čitača još nije dostupna. | Seed; inače `Missing` → `Deny` |
| S7 | Broj pokušaja | atributi `MaxAttempts`, `AttemptsUsed` | Tim 15 | `Assignment.MaxAttempts` postoji. `IAttemptStore` iz Assignments nudi samo `TryStartAsync`, bez čitanja broja pokušaja. | Seed |
| S8 | Status pokušaja | `ResourceDescriptor.Status` | ATT modul (ne postoji); KT1 `AttemptState` je simulator | Nema produkcionog izvora. Podrazumevano samo `InProgress` (odluka P2). | Seed |

Ugovor v2 (`IResourceAttributeResolver`, `ResourceDescriptor`) je isporučen. Imena atributa i vrednosti statusa su u `ResourceAttributeKeys`. Produkcioni izvor S5 je povezan za `attempt.create`; izvori dodela, pokušaja i laboratorijskih deskriptora i dalje moraju da obezbede pouzdan `CourseId` i svoje ostale atribute. Dok ti izvori nisu dostupni, Development seed puni probne atribute.

## 4. Ograničenja koja utiču na dizajn adaptera

1. **Isti objekat, dva interfejsa.** `CourseRoleAccessPolicy` za akcije sa vlasništvom (`attempt.read`, `attempt.submit`, `assignment.read.own`) proverava da objekat registrovan kao `IResourceDescriptorResolver` istovremeno implementira `IResourceOwnershipResolver`. Inače je odgovor `Deny`.
2. **Singleton i scope.** Host ima `ValidateScopes = true` i `ValidateOnBuild = true`, a registar politika se gradi kao singleton. Adapter ne sme direktno da zavisi od scoped servisa (npr. Team21 `ICourseService`).
   `Team21CourseStatusAttributeReader` koristi `IServiceScopeFactory` za scoped `ICourseStateReader`.
3. **Redosled registracije.** `AddAccessControl()` koristi `TryAdd` za čitač članstva i resolver. Registracija mora doći pre njega, kao što to radi `AddMembership(...)` na grani ACC-02.
4. **Čitač članstva.** Seed ne zamenjuje već registrovan pravi `IMembershipReader` (`TryAdd`), pa pravi čitač može da se koristi uz razvojne seed resurse.
5. **Bez mešanja izvora resursa.** Ako je pre `AddAccessDevelopmentSources` registrovan bilo koji `IResourceDescriptorResolver`, `IResourceOwnershipResolver` ili `IResourceAttributeResolver`, uključivanje seed-a uz `Access:DevelopmentSources=true` odmah baca grešku. Time se sprečava da G6 i G7 čitaju različite verzije kursa/vlasnika ili da se za isti tip resursa koriste seed i pravi resolver. Kad se uvede pravi izvor resursa, isključi se flag i registrišu se zajedno odgovarajući resolveri.
6. **Drugi korisnici istog čitača.** `RevisionPermissions` i `CourseAuditReadPolicy` takođe koriste `IMembershipReader`. Zamena praznog čitača stvarnim menja i njihovo ponašanje, pa je potrebna regresija.

## 5. Vlasnici izvora i šta se traži od njih

| Vlasnik | Šta se traži | Interfejs / mesto |
|---|---|---|
| Tim ACC-02 | Završeno: production čitač je spojen i poznato je ponašanje za `Active`, `Left`, `Suspended`, neupisanog korisnika i nedostupnu bazu | `StoreMembershipReader`, `AddMembership(...)` |
| Tim ACC-07 | Čitač vraća samo trenutno važeće delegacije (`RevokedAt == null && ExpiresAt > now`) kao ID-jeve radnji iz kataloga: `lab.read`, `attempt.read.course`, `attempt.review`, `audit.events.read` | `CourseMembership.DelegatedActions` |
| Team21 | Isporučeno: neutralni `ICourseStateReader`, implementacija i scoped DI registracija; ACC-08 povezuje stanje sa Access atributom | `ICourseStateReader` → `CourseStatus` |
| Tim 15 | Produkciona implementacija repozitorijuma dodela, izvor broja iskorišćenih pokušaja, potvrda granice roka (P1) | `IAssignmentRepository`, `Assignment.GetAvailability` |
| Laboratories | Neutralno čitanje kursa laboratorije po ID-u | `LabRevision.CourseId` |
| ATT | Izvor vlasnika i statusa pokušaja, odluka o statusima (P2) | — |

## 6. Razvojni seed

Kod: `Platform.Access/Infrastructure/Development/AccessDevelopmentSeed.cs`, `Platform.Access/Infrastructure/Resources/InMemoryResourceAttributeResolver.cs` i `Platform.Access/Composition/AccessDevelopmentServiceCollectionExtensions.cs`.

**Uključivanje.** Seed se registruje samo ako su ispunjena oba uslova: okruženje je `Development` i konfiguracija ima `Access:DevelopmentSources=true` (promenljiva okruženja `Access__DevelopmentSources=true`). Bez toga se ponašanje aplikacije ne menja.

Ako je pravi izvor članstva već registrovan, seed ga ne zamenjuje. Ako je registrovan bilo koji pravi resolver resursa, poziv sa uključenim seed flagom prekida pokretanje jasnom greškom; isključi flag i registruj kompletan skup stvarnih resolvera.

U API hostu, uključivanje ACC-08 Development izvora izostavlja LAB-ov razvojni most ka centralnim Access interfejsima, tako da se ne biraju izvori prema redosledu `TryAdd` registracija. LAB-ovi ugovori za direktne pozive ostaju registrovani; ovo ne predstavlja zajednički izvor članstva za sve module.

**Šta se registruje.**
- Stari portovi (kapija G6): `IMembershipReader`, `IResourceDescriptorResolver`, `IResourceOwnershipResolver` (isti objekat za poslednja dva).
- Ugovor v2: po jedan `IResourceAttributeResolver` za tipove `laboratory`, `assignment` i `attempt`.
- Obe strane se pune iz jedne liste deskriptora (`CreateDescriptors`), pa se kurs i vlasnik ne mogu razići.

**Dogovoreni razvojni podaci** (odluka u [#299](https://github.com/owlCoder/security-lab/issues/299), 2026-12-01). Ovaj seed je
isključivo ACC-08 Development/demo izvor; nije zajednički seed i ne zamenjuje
lokalne razvojne izvore drugih modula. Novi i izmenjeni ACC-08 primeri koriste
dogovorene ID-jeve:

| Nalog | ID | Seed uloga / članstvo |
|---|---|---|
| Administrator | `11111111-1111-1111-1111-111111111111` | Nema članstvo ni u jednom kursu |
| Student A | `22222222-2222-2222-2222-222222222222` | Student u OIB-2026 i OIB-2025 |
| Student B | `33333333-3333-3333-3333-333333333333` | Student u OIB-2026 i WEB-2026 |
| Teacher A | `44444444-4444-4444-4444-444444444444` | Teacher u OIB-2026 i OIB-2025 |
| Blocked student | `55555555-5555-5555-5555-555555555555` | Aktivno članstvo u OIB-2026; nalog mora biti odbijen zbog `AccountState.Blocked` |
| Teacher B | `66666666-6666-6666-6666-666666666666` | Teacher u WEB-2026 |
| Assistant A | `77777777-7777-7777-7777-777777777777` | Assistant u OIB-2026; delegacije ostaju ograničene na seed akcije |
| Former student | `88888888-8888-8888-8888-888888888888` | Članstvo `Left` u OIB-2026 |

| Kurs | ID | Stanje |
|---|---|---|
| OIB-2026 | `21000000-0000-0000-0000-000000000001` | Active |
| WEB-2026 | `21000000-0000-0000-0000-000000000002` | Active |
| OIB-2025 | `21000000-0000-0000-0000-000000000003` | Archived |

Seed uključuje raspoloživu dodelu za OIB-2025 i završen pokušaj kao demo
istoriju: čitanje sopstvenog istorijskog pokušaja ostaje dozvoljeno članu, dok
`attempt.create` na arhiviranom kursu mora biti odbijen. Administrator bez
članstva i blokirani student sa aktivnim članstvom takođe moraju biti odbijeni.

Identity seed sadrži samo naloge `1111…`, `2222…`, `4444…` i `5555…`;
ostale identitete ovaj ACC-08 demo mokuje lokalno. Postojeći seed/testovi drugih
modula nisu automatski migrirani i nemaju obavezu da koriste zajedničko
memorijsko skladište. Izuzetak je ACC-08 demo koji se menja ovde.

## 7. Otvorena pitanja

- **P1** Granica roka: Tim 15 predlaže `now <= EffectiveDueAtUtc`; konačnu potvrdu asistenta i obuhvat predaje treba razjasniti.
- **P2** Statusi pokušaja za `attempt.submit`. Odlučuju asistent i ATT.
- **P10** Redosled spajanja grana ACC-02 i ACC-07 sa granom ACC-08.
- Potvrda imena atributa u `ResourceAttributeKeys` (SP i NT).
- ACC-08 Development endpoint postoji samo uz `Access:DevelopmentSources=true`; koristi sintetičke seed ID-jeve i ne izlazi u Production.
- `scripts/acc08-demo.ps1` i `scripts/access-demo.ps1` pokrivaju HTTP demonstraciju; host mora biti pokrenut u Development režimu.

## 8. Dokaz rada

**Dodati fajlovi (`backend/`):**
- `Platform.Access/Domain/Constants/ResourceAttributeKeys.cs`
- `Platform.Access/Infrastructure/Resources/InMemoryResourceAttributeResolver.cs`
- `Platform.Access/Infrastructure/Development/AccessDevelopmentSeed.cs`
- `Platform.Access/Composition/AccessDevelopmentServiceCollectionExtensions.cs`
- `Platform.Access.Tests/DevelopmentSourcesTests.cs`
- `Platform.Access.Tests/DevelopmentAttributeResolverTests.cs`

**Izmenjen fajl:** `Platform.Api/Program.cs`, tri dodata reda iznad `AddAccessControl()`.

**Testovi:** `dotnet test backend/Platform.Access.Tests`
- Registracija: Production, Staging i Testing ostaju bez probnih izvora čak i sa uključenim flagom; Development bez flaga ostaje nepromenjen; već registrovan pravi čitač se ne zamenjuje.
- Odluke nad seed podacima, kroz engine (kapija G6) i kroz `OwnershipScopeGuard` (kapija G7): isti kurs sa tuđim pokušajem, student ili nastavnik drugog kursa, saradnik bez delegacije, student koji je napustio kurs, nepostojeći resurs, resurs pogrešnog tipa i blokiran nalog daju `Deny`; vlasnik, nastavnik svog kursa i saradnik sa delegacijom dobijaju `Allow`.
- Izvori atributa: nepoznat resurs i resurs drugog tipa vraćaju `null`, atributi su nepromenljivi, a nepotpuna dodela izlaže atribute kao `Missing`.

**Napomena o demou:** `/api/acc08-demo/{persona}` je Development-only route koji koristi centralni `RequireAccess` middleware i postojeći seed. Nije dostupno u Production i ne koristi stvarne studentske podatke. Skripta `scripts/acc08-demo.ps1` proverava pozitivne i negativne odgovore.

**Sledeći koraci:** završiti ACC-07 delegacije; potvrditi i implementirati preostale adaptere za Team21, Tim 15, Laboratories i ATT; održati regresiju za `RevisionPermissions` i `CourseAuditReadPolicy`; dodati ili proširiti ACC-08 HTTP demo. ACC-02 `StoreMembershipReader` više ne treba da se prilagođava JZ-evim seed-om.

## 9. Istorija izmena

| Datum | Izmena |
|---|---|
| 25. 11. 2026. | Popis izvora i razvojni seed (ugovor v2). |
| 29. 11. 2026. | ACC-02 označen kao spojen; ažuriran status P1. |
| 29. 11. 2026. | Dodat test snapshot-a delegacija i zaštita od zamene postojećeg membership čitača seed-om. |
| 29. 11. 2026. | Implementirani Development-only `/api/acc08-demo/{persona}` rute i persona subject provider. |