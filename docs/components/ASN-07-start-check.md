# Project component: ASN-07, provera preduslova pri pokretanju pokušaja

**Team:** 16

**Student:** Kristina Pavlovic (PR 144/2020)

**Specification requirements:** ASN-07 (povezano: ASN-04, ACC-05, ATT-03, ATT-06, EVAL-06)

## Responsibilities and boundaries

- Processes and user scenarios: student pokušava da pokrene zadatak. Server proverava da li dodela postoji, da li student sme da je pokrene, i tek onda da li je student uradio svaki preduslov (zadatak koji mora prvo, ASN-07). Ako nije, pokušaj se ne pravi, a student dobija samo kod odbijanja i ID-jeve zadataka koji fale. Provera se radi na serveru, ne u interfejsu.
- Contracts with other modules:
  - `IAssignmentPrerequisiteStore` (koristimo): preduslovi jedne dodele, modul `Platform.AssignmentPrerequisites` (Jovan, tim 16).
  - `CompletionPolicy.FindMissing` i `Identifiers` (koristimo): odluka šta znači „urađeno“ i koji zadaci fale, ista pravila koja koristi prikaz „zaključano“ (Tamara). Tako brava i poruka servera uvek govore isto.
  - `IAttemptOutcomeReader` (koristimo, ugovor definisao Jovan): stanje pokušaja i ishod evaluacije studenta. Modul za pokušaje i evaluaciju (ATT/EVAL) još ne postoji, pa koristimo privremenu `InMemoryAttemptOutcomeReader`.
  - `IAssignmentRepository`, `IStartAttemptAuthorization` i `StartAttemptService` (koristimo, ne menjamo): dodela, pravo pokretanja i kreiranje pokušaja, modul `Platform.Assignments` (tim 15).
  - `IAssignmentPrerequisiteGate` (nudimo): rezultat provere za jednu dodelu (`PrerequisiteCheckResult` sa poljima `IsUnlocked`, `MissingAssignmentIds`, `ReasonCode`), koristi ga i Tamara za prikaz.
- Implementation status: u modulu `Platform.AssignmentOverview` (folder `Prerequisites`) implementirani su `AssignmentPrerequisiteGate`, `GuardedStartAttemptService`, `PrerequisiteCheckResult`, `StartAttemptResult` i privremena `InMemoryAttemptOutcomeReader`, uz NUnit testove u `StartCheck`. Očekivane greške (dodela ne postoji, nema prava, preduslovi nisu ispunjeni) vraćaju se kao `StartAttemptResult` sa kodom razloga, bez izuzetaka (Result pattern). Izuzeci iz `StartAttemptService` Tima 15 (npr. dodela još nije dostupna) prolaze netaknuti, jer je to njihov kod. `GuardedStartAttemptService` je registrovan (`AddMyAssignments`), a endpoint tima 15 `POST /api/assignments/{id}/attempts` (`AssignmentAttemptsController`) ide kroz njega (#571), pa javna ruta ne može da zaobiđe proveru. Kontroler mapira ishod: `201` sa `attemptId`, `409 prerequisite_not_met` (samo kod, bez spiska preduslova, audit `access.denied`), isti `403 access_denied` za nepostojeću, skrivenu i nedozvoljenu dodelu, `409 attempt_limit_reached` / `assignment_unavailable` iz `StartAttemptService` i `503 assignments_unavailable` kad provera vrati ishod „preduslovi nedostupni“ ili port tima 15 nije dostupan. Otkaz zavisnosti koji izađe kao izuzetak još nije mapiran ispravno (otvoreni nalazi R-1 i R-2 u [završnom bezbednosnom pregledu](ASN-07-final-security-audit.md)): pad PostgreSQL-a preduslova ili `InvalidOperationException` iz izvora ishoda daje `409 assignment_unavailable`, a drugi izuzetak (npr. `TimeoutException`) `500` sa stack trace-om u Developmentu. Pokušaj se ni tada ne pravi. U Developmentu ishode daje `DevelopmentAttemptOutcomeReader`; van njega je registrovan `UnavailablePrerequisiteGate` (`503`). Prava implementacija `IAttemptOutcomeReader` (ATT/EVAL) ne postoji.

> **Ažurirano 05.12.2026. (Tim 16, bezbednosni pregled, revizija `eb1445c3`):** endpoint tima 15 (`POST /api/assignments/{id}/attempts`, PR #482) je u međuvremenu spojen na `main`, ali ne na ovu granu; i dalje poziva `StartAttemptService` direktno, bez ASN-07. *(Zastarelo od #571, `51189b35`: ruta je na timskoj grani i ide kroz `GuardedStartAttemptService`; v. Implementation status iznad.)* U omotaču su dodate provera vidljivosti dodele (P1, `AssignmentLookupService` tima 13) pre preduslova, filtriranje ID-jeva preduslova na one iz studentove ASN-02 liste (P2) i isti `access_denied` za nepostojeću, skrivenu i nedozvoljenu dodelu (P1b, nalaz Kristine Pavlović). Detalji i dokazi: [KT1/KT2 pregled, odeljak 6.1](ASN-02-ASN-07-KT1-KT2.md#61-asn-07-bezbednosna-verifikacija-tim-16) i [završni bezbednosni pregled](ASN-07-final-security-audit.md).

## Component architecture

```mermaid
flowchart LR
  subgraph T16["Tim 16: ASN-07"]
    GUARD["GuardedStartAttemptService<br/>(Kristina)"]
    GATE["AssignmentPrerequisiteGate<br/>(Kristina)"]
    OUT["PrerequisiteCheckResult"]
    STORE[["IAssignmentPrerequisiteStore<br/>(Jovan)"]]
    POL["CompletionPolicy.FindMissing<br/>(Jovan)"]
    READER[["IAttemptOutcomeReader<br/>ugovor: Jovan"]]
    MEM["InMemoryAttemptOutcomeReader<br/>(privremeno)"]
    VIEW["Prikaz zaključano<br/>(Tamara)"]
  end

  subgraph T15["Tim 15: ASN-04"]
    REPO[["IAssignmentRepository"]]
    AUTH[["IStartAttemptAuthorization"]]
    START["StartAttemptService"]
    ATTSTORE[["IAttemptStore"]]
  end

  ATT["Modul za pokušaje i evaluaciju<br/>(ATT/EVAL, još ne postoji)"]
  API["POST /api/assignments/{id}/attempts<br/>AssignmentAttemptsController (tim 15)"]

  API --> GUARD
  GUARD -->|dodela| REPO
  GUARD -->|sme li da pokrene| AUTH
  GUARD -->|preduslovi| GATE
  GATE -->|preduslovi dodele| STORE
  GATE -->|ishodi pokušaja studenta| READER
  READER -. trenutno .-> MEM
  READER -. planirano .-> ATT
  GATE -->|šta fali| POL
  GATE --> OUT
  VIEW -. koristi isti rezultat .-> OUT
  GUARD -->|samo ako je otključano| START
  START --> ATTSTORE
```

Pune strelice postoje u kodu. Isprekidane su planirane ili privremene veze. Kutije sa duplim ivicama su ugovori (interfejsi) na granici modula. Moduli tima 15 nisu menjani: `GuardedStartAttemptService` je omotač koji prvo proveri preduslove, pa tek onda pozove `StartAttemptService`.

## Data flow diagram

```mermaid
flowchart LR
  subgraph CLIENT["Granica poverenja: klijent (browser)"]
    S["Student"]
  end

  subgraph SERVER["Granica poverenja: server"]
    P1["P1 Učitaj dodelu"]
    P2["P2 Provera prava da pokrene<br/>(IStartAttemptAuthorization)"]
    P3["P3 Provera preduslova<br/>(Gate + CompletionPolicy)"]
    P4["P4 Pokretanje pokušaja<br/>(StartAttemptService)"]
    P5["P5 Odbijanje sa kodom"]
    D1[("D1 Dodele<br/>tim 15")]
    D2[("D2 Preduslovi dodela<br/>Jovo")]
    D3[("D3 Ishodi pokušaja<br/>privremeno u memoriji")]
    D4[("D4 Pokušaji<br/>tim 15")]
  end

  S -->|zahtev za pokretanje, ID dodele| P1
  P1 -->|čita dodelu| D1
  P1 --> P2
  P2 -->|nema prava| P5
  P2 -->|ima pravo| P3
  P3 -->|čita preduslove dodele| D2
  P3 -->|čita ishode studenta| D3
  P3 -->|nisu ispunjeni ili nejasno| P5
  P3 -->|ispunjeni| P4
  P4 -->|upisuje pokušaj| D4
  P4 -->|ID pokušaja| S
  P5 -->|403 / kod odbijanja| S
```

Sve što dolazi od klijenta je nepouzdano. Klijent šalje samo ID dodele: identitet studenta mora da dolazi iz sesije na serveru, a odluka o preduslovima se donosi na serveru. Provera prava (P2) ide pre provere preduslova (P3), da student koji nema pristup ne sazna šta je zaključano.

## Decisions and dependencies

| Tema | Odluka |
|---|---|
| Model preduslova | Veza je između **dodela istog kursa** (zadatak X zahteva zadatak Y), kako je definisano u modulu `Platform.AssignmentPrerequisites`. Zato nije potrebna veza dodela → laboratorija. |
| „Urađeno“ | Ne definišemo ga mi: koristimo `CompletionPolicy` (pokušaj mora biti završen, evaluacija završena i ishod uspešan, ili delimičan ako to nastavnik dozvoli). Tehnička greška evaluatora i neuspeh ne otključavaju. Pravila su opisana u dokumentu ASN-07 model preduslova. |
| Redosled provera | Dodela postoji, pa pravo pokretanja, pa preduslovi, pa pokušaj. Autorizacija je pre preduslova da se ne otkrije šta je zaključano onome ko nema pristup. Od P1 (`6b27cd22`) između prava i preduslova ide i vidljivost dodele (upis i grupa, ASN-05); od P1b (`eb1445c3`) nepostojeća, skrivena i nedozvoljena dodela daju isti `access_denied`. |
| Podrazumevano odbijanje | Nevalidan ili prazan ID studenta znači „zaključano“. Bez ishoda pokušaja preduslov nije ispunjen. |
| ID studenta | Dozvoljen skup znakova je isti kao u modulu preduslova (`Identifiers.IsValidPrincipalId`). Gate proverava ID unapred, jer `CompletionPolicy` za nevalidan ID baca izuzetak. |
| Kada se proverava | Samo pri pokretanju pokušaja (predlog iz modela preduslova); već započet pokušaj se ne prekida ako se preduslov doda kasnije. |
| Odgovor | `StartAttemptResult` sadrži samo kod odbijanja i ID-jeve zadataka koji fale, bez skrivenih kriterijuma i bez podataka o drugim studentima. Isti oblik koristi prikaz „zaključano“. HTTP odgovor `409 prerequisite_not_met` sadrži samo kod (`LockedAssignment_BodyHasOnlyTheCode`); ID-jeve student vidi samo u ASN-02 listi. Od P2 (`81506668`) navode se samo ID-jevi dodela iz studentove ASN-02 liste; zaključanost i dalje računa ceo skup preduslova. |
| Tuđi moduli | Ne menjamo `StartAttemptService`. Pravimo omotač `GuardedStartAttemptService`. |
| Zaobilaženje provere | Omotač štiti samo ako se svi pokušaji pokreću kroz njega. Jedina javna ruta za start (`AssignmentAttemptsController`) ide kroz omotač (#571); `StartAttemptService` se ne poziva direktno ni sa jedne rute. Provera unutar samog `StartAttemptService` (interfejs tima 15) bi uklonila i ovu pretpostavku. |
| Registracija i endpoint | U Developmentu je omotač povezan sa javnom rutom i razvojnim izvorom ishoda (#571); van Developmenta `UnavailablePrerequisiteGate` vraća `503`, pa se privremeni podaci nikad ne koriste u produkciji. |
| Poznato ograničenje | Dodela se učita dva puta (u omotaču i u `StartAttemptService`), što je cena toga da tuđi servis ostane netaknut. |

## Security requirements

- Server-side access checks: provera preduslova se radi u servisu na serveru, pre nego što se pokušaj kreira. Pravo pokretanja (`IStartAttemptAuthorization`) proverava se pre preduslova. Ako preduslovi nisu ispunjeni, `StartAttemptService` se ne poziva.
- Input validation and sensitive data: ID studenta se proverava pre bilo kakvog čitanja. Kod razloga ne sadrži ID-jeve, a odgovor samo kod i zadatke koji fale. Audit zapis nije deo ovog dela.
- Negative scenarios:

| Pretnja | Kontrola | Test |
|---|---|---|
| Student pokrene zadatak bez urađenog preduslova | odbijanje, pokušaj se ne kreira | `Start_WhenPrerequisiteMissing_ReturnsNotMet_AndCreatesNoAttempt` |
| Tuđi uspešan pokušaj otključa zadatak | provera po studentu | `OtherStudentsCompletion_DoesNotUnlock` |
| Preduslov nije urađen | zaključano, vraća šta fali | `Assignment_WhenPrerequisiteNotCompleted_IsLocked` |
| Predato, ali neocenjeno otključa zadatak | samo završen pokušaj se računa | `SubmittedButNotEvaluated_DoesNotUnlock` |
| Greška evaluatora otključa zadatak | tehnička greška nije prolaz | `TechnicalError_DoesNotUnlock` |
| Neuspešan ishod otključa zadatak | uspeh je uslov | `FailedOutcome_DoesNotUnlock` |
| Nevalidan ili prazan ID studenta | podrazumevano odbijanje | `InvalidStudentId_IsDenied` |
| Student bez prava sazna šta je zaključano | autorizacija pre preduslova | `Start_WhenNotAuthorized_ReturnsAccessDenied_NotPrerequisiteError` |
| Nepostojeća dodela otkrije da li dodela postoji | isti `access_denied` kao skrivena dodela i dodela bez prava (P1b) | `Start_WhenAssignmentNotFound_ReturnsAccessDenied`, `Start_NonexistentHiddenAndUnauthorizedAssignments_GiveIdenticalDenial` |
| Prazan ID studenta kroz omotač pokrene pokušaj | pristup odbijen, pokušaj se ne kreira | `Start_WhenStudentIdIsEmpty_ReturnsAccessDenied_AndCreatesNoAttempt` |
| Tuđi završen preduslov otključa zadatak pri pokretanju | provera po studentu u celom toku | `Start_WhenOtherStudentCompletedPrerequisite_StillLocked` |
| Neuspešan ishod preduslova otključa zadatak pri pokretanju | uspeh je uslov | `Start_WhenPrerequisiteOutcomeIsFailed_StillLocked` |
| Ispunjen preduslov zaobiđe proveru roka | `StartAttemptService` i dalje odbija dodelu koja još nije dostupna | `Start_WhenPrerequisiteMetButAssignmentNotYetAvailable_InnerServiceStillDenies` |
| Kod razloga otkrije ID studenta ili zadatka | opšti kod bez ID-jeva | `Start_WhenLocked_ReasonCodeHasNoStudentOrAssignmentIds` |
| Ispunjen uslov propusta (pozitivan) | otključano, pokušaj se pokreće | `Assignment_WhenPrerequisitePassed_IsUnlocked`, `Start_WhenPrerequisitePassed_CreatesAttempt` |

## Evidence of work

- Changed files / commit / pull request: PR #171 (grana `feature/ASN-07-6-start-check`, spojen u `feature/ASN-02-ASN-07`); naknadni PR prebacuje proveru na Result pattern. Fajlovi: `backend/Platform.AssignmentOverview/Prerequisites/*`, `backend/Platform.AssignmentOverview.Tests/StartCheck/*`, `docs/components/ASN-07-start-check.md`. Svi su novi fajlovi, nijedan postojeći nije menjan.
- Run instructions: `dotnet test backend/Platform.AssignmentOverview.Tests`
- Tests and results: `StartCheck` testovi: total 23, failed 0, succeeded 23, skipped 0, duration 0.3s (`dotnet test --filter "FullyQualifiedName~StartCheck"`, 5. 12. 2026, lokalno). Kasnije, sa bezbednosnim testovima tima 16 (`GuardedStartSecurityTests`): 53 prošlo, 0 neuspešnih, 0 preskočenih (revizija `eb1445c3` uz test iz završnog pregleda, 05.12.2026., lokalno).
- HTTP dokaz: `AssignmentStartPrerequisiteHttpTests` (`Platform.Tests`, na timskoj grani): direktan POST za zaključanu dodelu daje `409 prerequisite_not_met` i ne pravi pokušaj. Test celog toka `PrerequisiteFullFlowTests` ([ASN-07-full-flow.md](ASN-07-full-flow.md), T-28, #584, na grani) dodaje da posle uspešne prethodne dodele start vraća `201`; u njemu su `ISessionManager`, `IAccountStatusReader`, `IAntiforgery` i `IAttemptOutcomeReader` (`InMemoryAttemptOutcomeReader`) zamenjeni testnim implementacijama, jer ATT/EVAL ne postoji. Otkaz zavisnosti pri startu (R-1, R-2) još nema HTTP regresioni test, jer ispravka u kontroleru nije urađena.
- Next steps: `InvalidOperationException` iz zavisnosti na startu daje `409` umesto `503` (R-2; tim 15) i HTTP regresioni test za to (neuhvaćene greške, npr. timeout, već daju `503` bez detalja preko obrađivača, R-1, `DependencyFailureHttpTests`); prava implementacija `IAttemptOutcomeReader` kad ATT/EVAL postoje; provera unutar `StartAttemptService` preko interfejsa tima 15; pravo skladište pokušaja (`IAttemptStore`) radi atomičnosti limita.
