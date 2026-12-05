# Project component: ASN-02, prikaz dodela studentu (frontend)

**Team:** 16

**Student:** Strahinja Aćić (PR 127/2022)

**Specification requirements:** ASN-02, ASN-10 (povezano: ASN-07 prikaz „zaključano“, SEC-01, SEC-05, OPS-07, OPS-09, ASN-15 delimično)

## Responsibilities and boundaries

- Processes and user scenarios: prijavljen student otvara stranicu „Moji zadaci" (`/my-assignments`) i vidi laboratorije dodeljene na kursevima na koje je upisan: naziv kursa, revizija laboratorije, „dostupno od", rok, najveći broj pokušaja i status sa osnovnim razlogom (ASN-10): „Dostupno", „Još nije dostupno", „Rok je istekao", „Zaključano" ili „Arhivirano". Za zaključan zadatak stranica navodi koje zadatke iz iste liste student prvo mora da uradi. Za dostupan zadatak student može da klikne „Započni pokušaj"; server ponovo proverava sve uslove, a stranica prikazuje ishod. Stranica prikazuje tačno ono što vrati server i ne donosi bezbednosne odluke.
- Contracts with other modules:
  - `GET /api/me/assignments` (koristimo): endpoint (Lazar, tim 16), koji poziva `IMyAssignmentsService` (Danica, tim 16) i `AssignmentLockService` (Tamara, tim 16, ASN-07). Endpoint je zaštićen sa `RequireAccess("assignment.list.visible")`. Polje `availability` (ASN-10) računa `MyAssignmentsService` pravilom tima 15 (`Assignment.GetAvailability`), a endpoint ga spaja sa `isLocked` u `MyAssignmentAvailability.From`.
  - `POST /api/assignments/{id}/attempts` (koristimo): start pokušaja, tim 15 (ASN-04, Milan Bubulj, PR #482). Bez tela, sa headerom `Idempotency-Key` (GUID, nov za svaki klik). Odgovori: 201 `{attemptId, assignmentId}`; 409 `attempt_limit_reached`, `assignment_unavailable` ili `prerequisite_not_met` (ASN-07, dogovoreno sa Kristinom; telo sadrži samo kod, bez spiska preduslova); 403 `access_denied`; 401; 503 `assignments_unavailable`. Proveru preduslova i Development adaptere tima 15 uvezao je tim 16 umesto njih, uz njihovu saglasnost (vidi „Početak pokušaja" u tabeli zavisnosti).
  - Provera prijave (koristimo): `ProtectedRoute` i `AuthContext` preko `GET /api/auth/me` i sesijskog kolačića `SecurityLab.Session`, tim 1 (IDN-02).
  - `apiRequest` iz `frontend/src/api/http.ts` (koristimo): zajednički HTTP klijent frontenda.
- Implementation status: API klijent `frontend/src/api/myAssignments.ts`, stranica `frontend/src/pages/MyAssignmentsPage.tsx`, ruta `/my-assignments` iza `ProtectedRoute`, link „Moji zadaci" u navigaciji, kolona „Status" za ASN-07 i ASN-10, naziv kursa, dugme „Započni pokušaj" i 30 Vitest testova su implementirani. Na serveru: polje `availability` u odgovoru i backend testovi (dogovoreno sa Lazarom). Vremenska zona kursa i individualni rok u statusu (ASN-06) su planirani i zavise od drugih modula. Start na serveru radi kroz proveru preduslova (`GuardedStartAttemptService`, Kristina) u kontroleru tima 15; autorizacija je provera aktivnog upisa na kurs, a pokušaji se u Developmentu čuvaju u memoriji. Van Developmenta skladište pokušaja i provera preduslova još ne postoje, pa start vraća 503.

## Component architecture

```mermaid
%%{init: {"theme": "dark", "themeVariables": {"lineColor": "#7c8ba1"}}}%%
flowchart LR
  classDef default fill:#1e293b,stroke:#94a3b8,color:#f8fafc
  subgraph FE["Tim 16: ASN-02 frontend (Strahinja)"]
    PAGE["MyAssignmentsPage<br/>/my-assignments<br/>kolona Status"]
    CLIENT["getMyAssignments()<br/>myAssignments.ts"]
  end

  GUARD["ProtectedRoute<br/>provera prijave"]
  HTTP[["apiRequest<br/>http.ts"]]
  SES["Sesija<br/>tim 1 (IDN-02)"]
  ACC["RequireAccess<br/>assignment.list.visible"]
  API["GET /api/me/assignments<br/>(Lazar)"]
  SVC["MyAssignmentsService<br/>(Danica)<br/>+ availability, ASN-10"]
  LOCK["AssignmentLockService<br/>ASN-07 (Tamara)"]
  START["POST /api/assignments/{id}/attempts<br/>ASN-04 (tim 15)"]
  GATE["Provera preduslova<br/>ASN-07 (Kristina)"]

  GUARD -->|prijavljen| PAGE
  GUARD -->|GET /api/auth/me| SES
  PAGE -->|učitaj listu| CLIENT
  CLIENT --> HTTP
  HTTP -->|GET + sesijski kolačić| ACC
  ACC -->|dozvoljeno| API
  API -->|student iz sesije| SES
  API -->|IMyAssignmentsService| SVC
  API -->|zaključanost za listu| LOCK
  HTTP -->|POST + Idempotency-Key + CSRF| START
  START -->|GuardedStartAttemptService| GATE

  style FE fill:#0f172a,stroke:#60a5fa,stroke-width:3px,color:#f8fafc
  style PAGE fill:#1e3a8a,stroke:#93c5fd,color:#ffffff
  style CLIENT fill:#1e3a8a,stroke:#93c5fd,color:#ffffff
```

Blok sa plavim okvirom je moj deo. Kutija sa duplim ivicama je zajednički HTTP klijent frontenda. Stranica zavisi samo od `getMyAssignments()`, pa se u testovima zamenjuje lažnim serverom (`setFetcher`). Klijent proverava oblik odgovora, uključujući `isLocked`, `missingAssignmentIds` i `availability`, i zadržava samo dokumentovana polja; pogrešan oblik se prikazuje kao greška, a ne kao prazna lista.

## Data flow diagram

```mermaid
%%{init: {"theme": "dark", "themeVariables": {"lineColor": "#7c8ba1"}}}%%
flowchart LR
  classDef default fill:#1e293b,stroke:#94a3b8,color:#f8fafc
  subgraph CLIENT["Granica poverenja: klijent (browser), nepouzdano"]
    S["Student"]
    P1["P1 Prikaz liste i statusa<br/>MyAssignmentsPage"]
  end

  subgraph SERVER["Granica poverenja: server"]
    P2["P2 Endpoint + Access<br/>GET /api/me/assignments"]
    P3["P3 Filtriranje dodela i dostupnost<br/>MyAssignmentsService"]
    P4["P4 Zaključanost (ASN-07)<br/>AssignmentLockService"]
    D1[("D1 Sesije<br/>tim 1")]
    D2[("D2 Upisi na kurseve<br/>tim 10")]
    D3[("D3 Dodele<br/>tim 15")]
    D4[("D4 Preduslovi i ishodi pokušaja<br/>ASN-07, ATT/EVAL")]
    P5["P5 Start pokušaja<br/>tim 15 + ASN-07"]
  end

  S -->|"(1) otvara Moji zadaci"| P1
  P1 -->|"(2) GET bez parametara + kolačić"| P2
  P2 -->|"(3) čita ID studenta, proverava pristup"| D1
  P2 -->|"(4) ID studenta iz sesije"| P3
  P3 -->|"(5) čita aktivne kurseve"| D2
  P3 -->|"(6) čita dodele tih kurseva"| D3
  P3 -->|"(7) lista StudentAssignmentView + dostupnost"| P2
  P2 -->|"(8) lista dodela studenta"| P4
  P4 -->|"(9) čita preduslove i ishode"| D4
  P4 -->|"(10) isLocked, vidljivi preduslovi"| P2
  P2 -->|"(11) JSON lista sa availability, 401, 403 ili 503"| P1
  P1 -->|"(12) tabela sa statusom ili poruka"| S
  S -->|"(13) klik Započni pokušaj"| P1
  P1 -->|"(14) POST bez tela + kolačić + Idempotency-Key"| P5
  P5 -->|"(15) pristup, dostupnost, limit, preduslovi"| D4
  P5 -->|"(16) 201 ili 409/403/401/503 sa kodom"| P1

  style CLIENT fill:#2a0f12,stroke:#f87171,stroke-width:2px,stroke-dasharray:6 4,color:#fecaca
  style SERVER fill:#0b2414,stroke:#4ade80,stroke-width:2px,color:#bbf7d0
```

Browser je izvan granice poverenja: korisnik može da menja kod stranice i zahteve. Zato klijent ne šalje ID studenta (nema `?studentId=`), ne filtrira dodele, ne računa zaključanost i ne odlučuje da li je rok prošao (OPS-09); sve to radi server, sa serverskim satom (koraci 3 do 10). Status „Zaključano" je samo prikaz: početak pokušaja ponovo proverava preduslove na serveru (ASN-07, Kristina) i za zaključan zadatak vraća 409 `prerequisite_not_met`, bez kreiranja pokušaja. `ProtectedRoute` je samo pogodnost za korisnika, a podatke štite 401 i 403 sa servera.

## Decisions and dependencies

| Tema | Odluka / zavisnost |
|---|---|
| Ko filtrira dodele | Samo server (Danica, Lazar). Frontend ne filtrira i ne šalje ID studenta. |
| Zaključanost (ASN-07) | Računa je server (Tamara, `AssignmentLockService`). Frontend prikazuje `isLocked`; preduslov imenuje samo ako je dodela već u studentovoj listi, inače ga ne prikazuje. Server već šalje samo vidljive preduslove, ovo je dodatna zaštita. |
| Rok i dostupnost (ASN-10) | Server vraća `availability`: `available`, `notYetAvailable`, `deadlinePassed`, `locked`, `archived` (nepoznato: `unavailable`). Pravilo je jedno, tima 15 (`Assignment.GetAvailability`); vremenska pravila imaju prednost, a `locked` važi samo za inače dostupnu dodelu. Frontend samo prevodi vrednost i ne gleda sat pregledača (OPS-09). Nepoznatu vrednost prikazuje kao „Nije dostupno", nikad kao „Dostupno". Individualni rok (ASN-06) još nije povezan (šalje se `null`). |
| Endpoint `GET /api/me/assignments` | Lazar, tim 16: implementiran (PR #132, #137). Za Development koristi privremene podatke dok tim 10 (ACC-02) i tim 15 (ASN-04, ASN-06) ne povežu prave module. |
| Provera pristupa | Na serveru: `RequireAccess("assignment.list.visible")` (ACC-05). Odbijanje daje 403, a stranica tada ne prikazuje podatke; frontend se zbog toga ne menja. |
| Servis nedostupan | Endpoint vraća 503 (`service_unavailable`) kada modul nije povezan; stranica prikazuje opštu poruku bez podataka i bez internih detalja. |
| Sesija | Tim 1 (IDN-02): `GET /api/auth/me` i kolačić `SecurityLab.Session`, koristi se postojeći `ProtectedRoute`. |
| Nazivi kursa i laboratorije | Naziv kursa: `courseName` u odgovoru (Lazar, PR #494, preko modula kurseva tima 21; `null` kad nije dostupan). Naziv laboratorije: `labTitle` u odgovoru (ASN-07; u Developmentu iz privremenih podataka, inače `null`). Stranica prikazuje naziv, a ispod njega ID revizije; bez naziva prikazuje ID revizije. Isti naziv stoji i kod zaključane dodele („Prvo uradite: …“). |
| Vremenska zona kursa (ASN-15) | API je ne vraća; do tada lokalna zona sa oznakom. |
| Početak pokušaja | Dugme „Započni pokušaj" se prikazuje samo kad server kaže `available`, ali je samo prečica: server ponovo proverava pristup, dostupnost, limit (ASN-04) i preduslove (ASN-07). Za vreme slanja dugme je onemogućeno, a dupli klik šalje jedan zahtev. Poruke zavise samo od koda; tekst sa servera se ne prikazuje, a nepoznat kod nikad nije uspeh. Posle odgovora lista se osvežava. Endpoint je u `main` (PR #482, tim 15). Pošto tim 15 svoj deo nije uradio, tim 16 ga je, uz njihovu saglasnost, minimalno dovršio: kontroler ide kroz `GuardedStartAttemptService` (redosled: dodela, autorizacija, vidljivost, preduslovi, pa nepromenjen `StartAttemptService`); `IStartAttemptAuthorization` je `EnrollmentStartAttemptAuthorization` (aktivan student kursa, preko `ICourseEnrollmentCheck`, fail closed); `IAttemptStore` je u Developmentu `DevelopmentAttemptStore` (limit i novi pokušaj u jednom koraku pod zaključavanjem, isti `Idempotency-Key` vraća isti pokušaj). `IDeadlineExtensionStore` je u Developmentu samo za čitanje (`DevelopmentDeadlineExtensionStore`, nema individualnih rokova), jer je uvek nedostupno skladište rušilo celu listu na 503; upis produženja i dalje vraća 503. Van Developmenta ostaju nedostupna skladišta (503) i `UnavailablePrerequisiteGate`. |
| Mock režim (`npm run dev:mock`) | Ne koristi se: provera prijave (`AuthContext`) ne prolazi kroz mock, pa zaštićene stranice tamo nisu dostupne. Demo ide na pravom API-ju. |

## Security requirements

- Server-side access checks: frontend ih ne zamenjuje. Podatke štiti endpoint (sesija iz kolačića, `assignment.list.visible`, filtriranje po aktivnim kursevima, zaključanost računata na serveru). Na 401, 403 i 503 stranica ne prikazuje podatke; na 401 nudi ponovnu prijavu.
- Input validation and sensitive data:
  - Odgovor servera se proverava pre prikaza; zadržavaju se samo `assignmentId`, `courseId`, `publishedLabRevisionId`, `availableFromUtc`, `dueAtUtc`, `maxAttempts`, `isLocked`, `missingAssignmentIds`, `availability`, `courseName` i `labTitle` (stariji odgovor bez `labTitle` se prihvata kao `null`).
  - Naziv kursa je samo za prikaz; kad je `null`, prikazuje se „Naziv kursa nije dostupan", a ne ID kursa.
  - Razlog nedostupnosti je samo ishod pravila (npr. „Rok je istekao"), bez internih pravila dodele kao što je `AllowStartAfterDeadline` (ASN-10).
  - Preduslov koji nije u studentovoj listi se ne prikazuje, ni kao ID; time stranica ne otkriva skrivene zadatke ni pravila drugih grupa (ASN-07, ASN-10).
  - Tekst iz API-ja se prikazuje kao tekst (React escaping, bez `dangerouslySetInnerHTML`) (SEC-05).
  - Vremena stižu u UTC i prikazuju se u lokalnoj zoni korisnika sa oznakom zone. ASN-15 traži zonu kursa, koju API još ne vraća. Prikaz je informativan: dostupnost i rok proverava server (OPS-09).
  - Status je napisan rečima, ne samo bojom. Poruke o grešci ne otkrivaju interne detalje, a dugme i link rade sa tastature (OPS-07).
- Negative scenarios:

| Pretnja / situacija | Kontrola | Test |
|---|---|---|
| Klijent bira čije dodele čita (IDOR) | zahtev nema parametre ni telo, student dolazi iz sesije | `sends GET to /api/me/assignments without a body or a student ID` |
| Server vrati interno polje (npr. `allowStartAfterDeadline`) | klijent zadržava samo dokumentovana polja | `keeps only the documented fields` |
| Neispravan ili izmenjen odgovor | provera oblika, prikaz greške | `rejects a response with the wrong shape` |
| Neispravan status zaključanosti | `isLocked` mora biti boolean, `missingAssignmentIds` niz stringova | `rejects a response without a valid lock status` |
| Nepoznata ili nova vrednost dostupnosti | prikaz „Nije dostupno", nikad „Dostupno"; na serveru nepoznat ishod daje `unavailable` | `shows an unknown availability as unavailable, never as available`; backend `UnknownAvailability_FailsClosed` |
| Pregledač sa pogrešnim satom odlučuje o roku | status dolazi sa servera | `takes availability from the server, not from the browser clock (OPS-09)` |
| Polje `availability` nestane iz odgovora | ugovor odgovora i tačne vrednosti su zaključani testovima | backend `ResponseContainsOnlyStudentVisibleFields`, `Availability_IsMappedToStableValues` |
| Otkrivanje skrivenog zadatka kroz razlog zaključavanja | prikazuju se samo preduslovi iz studentove liste, bez ID-jeva | `never shows a prerequisite that is not in the student list` |
| Interni ID kursa prikazan studentu | kad naziv nije dostupan, prikazuje se neutralan tekst | `shows a neutral text instead of the course ID when the name is not available` |
| Klijent bira studenta pri startu | POST nema telo ni ID studenta; student iz sesije | `sends POST without a body or a student ID and with a new Idempotency-Key each time` |
| Preusmeravanje zahteva kroz ID dodele | ID se kodira u putanji | `cannot be pointed at another route through the assignment ID` |
| Dvostruki start (dupli klik, ponovljen zahtev) | jedan zahtev dok traje slanje; nov `Idempotency-Key` po startu, server za isti ključ vraća isti pokušaj | `a double click sends only one start request` |
| Start zaključanog, isteklog ili nedostupnog zadatka iz interfejsa | dugme samo za `available`; server svejedno proverava | `offers the button only when the server says the assignment is available` |
| Start preko limita ili bez preduslova | odbija server (409), stranica prikazuje razlog | `shows the attempt limit refusal (ASN-04)`, `shows the server refusal for unmet prerequisites (ASN-07)`; backend `LockedAssignment_Returns409PrerequisiteNotMet_AndCreatesNoAttempt`, `AboveMaxAttempts_Returns409AttemptLimit_AndCreatesNothing` |
| Zaobilaženje zaključanosti direktnim POST-om | server proverava preduslove pre starta; pokušaj se ne kreira | backend `LockedAssignment_Returns409PrerequisiteNotMet_AndCreatesNoAttempt` |
| Otkrivanje preduslova kroz odgovor na start | telo 409 sadrži samo `code` | backend `LockedAssignment_BodyHasOnlyTheCode` |
| Saznanje da je tuđa dodela zaključana | autorizacija ide pre preduslova; neupisan korisnik dobija 403 | backend `NotEnrolled_LockedAssignment_Gets403_NotPrerequisiteNotMet` |
| Start tuđe ili nepostojeće dodele | isti 403 za obe, bez pokušaja | backend `ForeignCourseAndUnknownAssignment_GetSame403` |
| Ponovljen zahtev troši dva pokušaja | isti ključ vraća isti pokušaj, broji se jednom | backend `UnlockedAssignment_Returns201_AndSameKeyReturnsSameAttempt` |
| Odbijen start bez traga | odbijanje zbog preduslova ide u centralni audit kao `access.denied` | backend `LockedAssignment_IsAuditedAsDenied` |
| Razvojno skladište van Developmenta | van Developmenta ostaju nedostupna skladišta (503) | backend `Stores_OutsideDevelopment_AreUnavailable` |
| Nepoznat ili zlonameran kod greške | opšta poruka, nikad uspeh, bez teksta sa servera | `never reports success for an unknown refusal and never shows the server text`, `maps every agreed refusal to its own text and anything unknown to a generic one` |
| Uspeh za pogrešnu dodelu | odgovor mora da sadrži istu dodelu | `rejects a success response for a different assignment` |
| Istekla ili nepostojeća sesija | 401: poruka i link za prijavu, bez podataka | `401 asks the user to log in again and shows no data` |
| Pristup odbijen | 403: poruka o zabrani, bez podataka | `403 shows a denial and no data` |
| Servis nedostupan na serveru | 503: opšta poruka, bez podataka | `503 shows an error and no data` |
| Server nedostupan | poruka o grešci umesto lažne prazne liste | `network failure shows an error instead of an empty list` |
| XSS kroz podatke iz API-ja | prikaz kao tekst, i u tabeli i u razlogu zaključavanja | `renders server text as plain text, never as HTML (SEC-05)`, `renders prerequisite names as plain text, never as HTML (SEC-05)` |
| Rok pogrešno protumačen zbog vremenske zone | prikaz sa oznakom zone | `shows the deadline with a time zone label` |

Pozitivni scenariji: `shows every assignment returned by the server`, `shows a message when the student has no assignments`, `shows the lock status computed by the server (ASN-07)`, `shows the basic reason computed by the server (ASN-10)`, `starts the attempt, reports success and reloads the list`. Backend: `Availability_IsAvailable_BetweenStartAndDeadline`, `Availability_IsNotStarted_BeforeAvailableFrom`, `Availability_IsExpired_AfterDeadline`, `Availability_FollowsAllowStartAfterDeadline`, `Availability_IsArchived_ForArchivedAssignment` (fiksni serverski sat).

## Evidence of work

- Changed files / commit / pull request: backend (ASN-10) `StudentAssignmentView`, `MyAssignmentsService`, `MyAssignmentsEndpoints` (`MyAssignmentAvailability`) i testovi u `Platform.AssignmentOverview.Tests` i `Platform.MyAssignments.Tests`; frontend `frontend/src/api/myAssignments.ts`, `frontend/src/pages/MyAssignmentsPage.tsx`, `frontend/src/__tests__/myAssignments.test.tsx`, `frontend/src/App.tsx` (ruta), `frontend/src/components/AppShell.tsx` (link); grana `feature/ASN-02-3-frontend`, PR ka `feature/ASN-02-ASN-07` (KT1: PR #143; KT2: PR #439 i ASN-10).
- Run instructions:
  1. Backend i baza po `README.md` i `docs/DEVELOPMENT.md`: `.env`, `docker compose up -d db`, lokalna Audit baza (odeljak „Local Audit database required by Identity login"; bez nje prijava vraća 503), pa `dotnet run --project backend/Platform.Api --urls http://localhost:5080`.
  2. `cd frontend`, `npm ci`, `npm run dev`, pa <http://localhost:5173>.
  3. Prijava kao `student@example.com` (lozinka iz `.env`), link „Moji zadaci". Očekivano u Development podacima: četiri dodele sa kurseva „Osnove informacione bezbednosti" i „Bezbednost veb aplikacija", bez dodele sa kursa „OIB — prethodna generacija"; `rev-sql-injection-2` je „Zaključano" uz „Prvo uradite: rev-sql-injection-1", a `rev-xss-2` je „Dostupno".
  4. „Započni pokušaj" za `rev-xss-2`: „Pokušaj je pokrenut." Za `rev-xss-1` (najviše 2 pokušaja) treći klik daje „Iskoristili ste sve pokušaje za ovaj zadatak." Direktan POST za `rev-sql-injection-2` vraća 409 `prerequisite_not_met`. Pokušaji su u memoriji i nestaju pri restartu API-ja.
- Tests and results:
  - `cd frontend`, `npm test`: svi testovi prolaze (od toga 30 za ASN-02 frontend); `npm run build` prolazi.
  - Backend za isti tok: `Platform.MyAssignments.Tests` 51/51, `Platform.AssignmentOverview.Tests` 83/83 i `Platform.Tests` (Assignments, uključujući `AssignmentStartPrerequisiteHttpTests` i `AssignmentCommandsCompositionTests`) 278/278.
  - Ručno (KT1), na pokrenutom API-ju sa PostgreSQL-om, kroz frontend proxy: bez prijave `/my-assignments` preusmerava na prijavu, a `GET /api/me/assignments` vraća 401. Kao `student@example.com` lista ne sadrži dodelu sa `course-other` i ima `Cache-Control: no-store`. Dodat `?studentId=` drugog korisnika ne menja rezultat.
- Next steps: vremenska zona kursa kad je API doda (ASN-15); individualni rok (ASN-06) i otkazana dodela (ASN-09) u `availability`; pravo skladište pokušaja i individualnih rokova (tim 15, baza) umesto razvojnih; preusmerenje na stranicu pokušaja kad ona postoji.
