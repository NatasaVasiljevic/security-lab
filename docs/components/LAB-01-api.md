# Komponenta projekta: LAB-01 API (kreiranje, citanje i preimenovanje laboratorije)

**Tim:** 14

**Student:** Predrag Radovanović (PR 147/2023)

**Zahtevi iz specifikacije:** LAB-01 (kreiranje laboratorije sa trajnim ID; kriterijum: ID ostaje isti kroz revizije i izmene naslova). Zajednicki zahtevi koje ovaj deo pokriva: SEC-01 (serverska autorizacija), SEC-05 (validacija ulaza), ACC-04 (autorizacija nad konkretnim resursom), ACC-05 (podrazumevano odbijanje), OPS-07 (poruke o gresci bez tajni).

**Grane:** KT1 `feature/LAB-01-api` (PR #78), KT2 `feature/LAB-01-api-contract-tests` (PR #237), provera sa pravom prijavom `docs/LAB-01-real-login-check`

## Odgovornosti i granice

- **Procesi i scenariji:**
  - Nastavnik kreira laboratoriju na kursu na kome predaje: `POST /api/laboratories` sa telom `{ "title": "...", "courseId": "..." }`. Server dodeljuje `Id`, autora (iz identiteta pozivaoca), status `Draft` i UTC vreme kreiranja, i vraca `201 Created` + `Location`. Ulogu na kursu proverava LAB-03 (`LabCoursePolicy`).
  - Nastavnik cita svoju laboratoriju: `GET /api/laboratories/{id}` vraca `200` ili `404`.
  - Nastavnik menja naslov svoje laboratorije: `PATCH /api/laboratories/{id}/title`; `Id`, kurs, autor, status i vreme kreiranja ostaju isti.
  - `/api/labs` je alias iz timskog plana: iste rute, isti handleri i iste provere. `Location` uvek pokazuje kanonsku putanju `/api/laboratories`.
- **Sta ovaj deo NE radi:** ne cuva podatke sam (koristi `ILaboratoryRepository`), ne menja domenska pravila (`Laboratory`), ne odredjuje ko je clan kursa (LAB-03, `ICourseMembership`), ne izdaje objavljene revizije (REV-01) i ne bira jezik sadrzaja (LAB-07).
- **Ugovori sa drugim delovima:**

| Veza | Svrha | Stanje |
| --- | --- | --- |
| `IIdentityContext` (lokalni port LAB modula) | ko je pozivalac | aplikacija: `SessionLabIdentityContext` nad pravom IDN sesijom (PR #468, Natasa); `FakeIdentityContext` (`X-Test-User`) samo u automatizovanim testovima, uz `Laboratories:UseTestIdentity=true` u Development-u |
| `IAccessDecision` (lokalni port LAB modula) | sme li pozivalac da izvrsi radnju | aplikacija: `SessionAccessDecision` (prijavljen korisnik i poznata radnja; ulogu na kursu i vlasnistvo proverava `LaboratoryService`); testovi: `FakeAccessDecision` |
| Centralni ACC-05 middleware (`RequireAccess`) | ista provera radnje kroz `LaboratoryAccessPolicy` | povezano (issue #185, opis u `LAB-03.md`) |
| `ICourseMembership` + `LabCoursePolicy` / `LabOpenPolicy` (LAB-03) | uloga na kursu pri kreiranju i citanju | povezano; LAB-01 samo prosledjuje `courseId` i mapira ishod u HTTP odgovor |
| `ILaboratoryRepository` | cuvanje i citanje | `PostgresLaboratoryRepository` kada postoji `ConnectionStrings:Authoring`; bez nje u Development-u `InMemoryLaboratoryRepository`, a van njega `UnavailableLaboratoryRepository` (bez tihog upisa u memoriju) |
| `Laboratory` (domen) | trajni ID, validacija naslova, obavezan kurs | koristi se `Create` za kreiranje i `Rename()` za izmenu |
| Frontend `api/labs.ts`, `CreateLabForm`, `RenameLabForm` (Marija) | salje `{ title, courseId }` i `{ title }` uz kolacic sesije i CSRF, cita `id` iz odgovora i prevodi kodove gresaka | uradjeno po ugovoru dogovorenom u KT2 (sekcija ispod); kurseve za formu ucitava iz ACC-01 (tim 21) |

- **Stanje implementacije:** POST, GET po ID-u i PATCH naslova su implementirani i pokriveni HTTP i jedinicnim testovima. U KT2 su dodati negativni testovi za ugovor (neispravan JSON, polja koja klijent ne sme da zada, tudja laboratorija, sadrzaj poruka o gresci), ugovor zahteva i odgovora je dogovoren sa frontendom, a ceo tok je rucno proveren kroz aplikaciju. Posle PR-a #468 ceo tok je proveren i sa pravom prijavom (sekcija "KT2: provera sa pravom prijavom").

## Ugovor zahteva i odgovora (dogovoreno sa Marijom, KT2)

**Kreiranje:** `POST /api/laboratories`, `Content-Type: application/json`, najvise 4 KB.

```json
{ "title": "RBAC", "courseId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa" }
```

**Promena naslova:** `PATCH /api/laboratories/{id}/title`, isto zaglavlje i limit.

```json
{ "title": "RBAC v2" }
```

Server cita samo navedena polja. Ostala polja (`id`, `createdBy`, `status`, `createdAt`, i `courseId` kod PATCH-a) se ignorisu, bez obzira na velicinu slova u imenu polja.

**Uspesan odgovor** (201 za POST, 200 za GET i PATCH):

```json
{
  "id": "b0427232-f9f6-4d59-b97c-3deb1c729e65",
  "courseId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
  "title": "RBAC",
  "status": "Draft",
  "createdBy": "11111111-1111-1111-1111-111111111111",
  "createdAt": "2026-11-26T00:45:07.3592247+00:00"
}
```

**Odgovori sa greskom:**

| Status | Telo | Kada | Poruka korisniku na frontendu (dogovor) |
| --- | --- | --- | --- |
| 400 | `{ "code": "INVALID_BODY", "message": "Request body is invalid." }` | telo nije JSON, nije `application/json`, vece od 4 KB, prazno ili nije objekat | "Zahtev nije ispravan. Osvezite stranicu i pokusajte ponovo." |
| 400 | `{ "code": "INVALID_TITLE", "message": "Laboratory title is required and must not exceed 200 characters." }` | naslov nedostaje, prazan je ili ima vise od 200 znakova | poruka uz polje naslova |
| 400 | `{ "code": "INVALID_COURSE", "message": "Laboratory course is required." }` | `courseId` nedostaje ili je `Guid.Empty` (samo POST) | "Izaberite kurs na kome predajete." uz polje kursa |
| 401 | ProblemDetails `{ "type", "title", "status" }` uz `correlationId` ili `traceId` | nema prijave ili je IDN sesija nevazeca; `X-Test-User` u aplikaciji ne vazi | "Niste prijavljeni. Prijavite se i pokusajte ponovo." |
| 403 | ProblemDetails, naslov `Access denied` | uloga ne dozvoljava radnju, ili nastavnik ne predaje na trazenom kursu (isti odgovor za postojeci i nepostojeci kurs) | "Nemate dozvolu za ovu radnju. Server je odbio zahtev." + ID zahteva |
| 404 | `{ "code": "NOT_FOUND", "message": "Laboratory was not found." }` | laboratorija ne postoji **ili** nije pozivaocu dostupna (isti odgovor) | "Laboratorija nije pronadjena." |
| 500 | ProblemDetails `Unexpected error` + `traceId` | neocekivana greska | "Doslo je do greske. Pokusajte ponovo." |

Frontend prikazuje ove poruke (Marija, KT2); tekst sa servera se ne prikazuje.

Redosled provera pri kreiranju: identitet i radnja (401/403), telo (400 `INVALID_BODY`), kurs (400 `INVALID_COURSE`), uloga na tom kursu (403), naslov (400 `INVALID_TITLE`). Kurs se proverava pre naslova, pa ko nije nastavnik na kursu ne dobija ni povratnu informaciju o naslovu. Kod PATCH-a: identitet i radnja, telo, vlasnistvo (404), naslov (400). Odbijen zahtev ne menja skladiste.

## Matrica odluka o pristupu (Subject – Action – Resource)

| Subjekat | Radnja | Resurs | Odluka |
| --- | --- | --- | --- |
| neprijavljen / nevazeca sesija / samo `X-Test-User` | bilo koja | bilo koji | Deny, 401 |
| Student na kursu | `laboratory.create` | nova laboratorija | Deny, 403 (LAB-03, uloga na kursu) |
| Student | `laboratory.rename` | bilo koja laboratorija | Deny, 404 sa pravom prijavom (isto kao nepostojeca); u test rezimu platformska uloga Student dobija 403 vec u globalnoj proveri |
| Student | `laboratory.read` | nacrt ili laboratorija tudjeg kursa | Deny, 404 (isto kao nepostojeca; LAB-03, `LabOpenPolicy`) |
| Nastavnik na kursu C | `laboratory.create` | nova laboratorija na kursu C | Allow, 201 |
| Nastavnik koji ne predaje na kursu C | `laboratory.create` | nova laboratorija na kursu C | Deny, 403 |
| Nastavnik, autor, na kursu laboratorije | `laboratory.read`, `laboratory.rename` | sopstvena laboratorija | Allow, 200 |
| Nastavnik, nije autor (i kad predaje na istom kursu) | `laboratory.read`, `laboratory.rename` | tudja laboratorija | Deny, 404 (isti odgovor kao za nepostojecu) |
| bilo ko | nepoznata radnja | bilo koji | Deny (nema politike) |
| blokiran ili arhiviran nalog | bilo koja | bilo koji | Deny (centralni ACC-05, status naloga preko `LabCaller`) |

Prijava se proverava pre ACC-05 (IDN sesija), radnja u centralnom middleware-u i `AccessCheckFilter`, uloga na kursu u `LabCoursePolicy`/`LabOpenPolicy`, a vlasnistvo u `LaboratoryService`.

### Zasto tudja laboratorija vraca 404, a ne 403

Zadatak za KT2 pominje 403 za PATCH tudje laboratorije. Zadrzan je 404, isti kao za nepostojecu laboratoriju:

- 403 bi potvrdio da laboratorija sa tim ID-em postoji, pa bi napadac mogao da proverava ID-eve (enumeracija, IDOR).
- Isto pravilo vec vazi za `GET /{id}` (LAB-01 i LAB-03, `LAB-03.md`, "Zasto 404, a ne 403") i za pretragu (LAB-05). Drugaciji odgovor samo za PATCH bi bio nedosledan i otkrivao bi isto sto GET krije.
- 403 ostaje za slucajeve kada problem nije konkretan resurs: pogresna uloga (student) ili kurs na kome nastavnik ne predaje.

To proverava `PatchLabTitle_ForeignLab_ReturnsSameResponseAsMissingAndKeepsTitle`: status i telo odgovora za tudju i nepostojecu laboratoriju su identicni, i kada drugi nastavnik predaje na istom kursu.

## Dijagram arhitekture API sloja

Sve strelice oznacavaju postojece veze.

```mermaid
flowchart TB
  CLIENT["Klijent (frontend, curl, testovi)"] -->|"HTTP /api/laboratories, /api/labs"| ACC5

  subgraph API["Platform.Api / Modules/Laboratories"]
    direction TB
    ACC5["RequireAccess (ACC-05)<br/>LaboratoryAccessPolicy: 401 / 403"]
    ROUTES["LaboratoriesEndpoints<br/>POST /, GET /{id:guid}, PATCH /{id:guid}/title"]
    SAFE["SafeErrors filter<br/>neocekivana greska: genericki 500 + traceId"]
    FILTER["AccessCheckFilter (RequireLabAccess)<br/>401 / 403 pre citanja tela"]
    BODY["ReadBodyAsync -> BodyReadResult<br/>JSON, max 4 KB, samo title i courseId (400)"]
    SERVICE["LaboratoryService<br/>autor iz identiteta, kurs (400/403), vlasnistvo (404)"]
    COURSE["LabCoursePolicy / LabOpenPolicy<br/>ICourseMembership (LAB-03)"]
    DOMAIN["Domain: Laboratory<br/>novi Id na serveru, Rename cuva Id i kurs"]
    REPO[["ILaboratoryRepository"]]

    ACC5 --> ROUTES --> SAFE --> FILTER --> BODY --> SERVICE
    SERVICE --> COURSE
    SERVICE --> DOMAIN
    SERVICE --> REPO
  end

  REPO --> PG[("PostgreSQL (ConnectionStrings:Authoring)")]
  REPO --> MEM[("InMemory, samo Development bez baze")]
  FILTER --> IDC["IIdentityContext<br/>aplikacija: SessionLabIdentityContext<br/>testovi: FakeIdentityContext"]
  FILTER --> ACD["IAccessDecision<br/>aplikacija: SessionAccessDecision<br/>testovi: FakeAccessDecision"]
  IDC --> IDN["IDN sesija (kolacic), PR #468"]
```

## DFD sa granicom poverenja klijent–server

```mermaid
flowchart LR
  T["Nastavnik / student<br/>(nepouzdana zona)"]

  subgraph BROWSER["Klijent: nepouzdana zona"]
    FE["Frontend / HTTP klijent<br/>salje title, courseId,<br/>kolacic sesije i CSRF token"]
  end

  T -->|"naslov, kurs, ID laboratorije"| FE

  subgraph SERVER["Server: granica poverenja"]
    P1(("1. Identitet<br/>IDN sesija"))
    P2(("2. Uloga i poznata radnja<br/>ACC-05 + IAccessDecision"))
    P3(("3. Citanje i validacija tela<br/>title, courseId, max 4 KB"))
    P4(("4. Slucaj upotrebe<br/>kurs, autor, vlasnistvo"))
    D1[("Laboratorije<br/>ILaboratoryRepository")]
    D2[("Clanstvo na kursu<br/>ICourseMembership")]
    LOG[("Serverski log<br/>odbijanja, kreiranja, greske")]

    P1 -->|"subjekat ili anoniman"| P2
    P2 -->|"dozvoljeno"| P3
    P3 -->|"ispravan naslov i kurs"| P4
    D2 -->|"uloga pozivaoca na kursu"| P4
    P4 -->|"nova laboratorija / izmena naslova"| D1
    D1 -->|"sacuvana laboratorija"| P4
    P2 -->|"radnja, korisnik, razlog odbijanja"| LOG
    P4 -->|"laboratoryId, createdBy (bez tajni)"| LOG
  end

  FE ==>|"HTTP zahtev: preko granice poverenja"| P1
  P1 -->|"401"| FE
  P2 -->|"403"| FE
  P3 -->|"400 INVALID_BODY / INVALID_TITLE / INVALID_COURSE"| FE
  P4 -->|"201 / 200 / 403 / 404 NOT_FOUND"| FE
```

Sve sto dolazi preko granice poverenja smatra se nepouzdanim: naslov, kurs, ID iz putanje, kolacic sesije i CSRF token (server ih proverava), eventualno `X-Test-User` (u aplikaciji se ne uzima u obzir) i dodatna polja u JSON-u (`id`, `createdBy`, `status`, `createdAt`). `Id`, autor, status i vreme nastaju na serveru, a kurs se proverava na serveru. Odbijen zahtev nikad ne stize do skladista.

## Model pretnji: imovina -> zloupotreba -> kontrola -> test

| Imovina | Moguca zloupotreba | Kontrola | Test |
| --- | --- | --- | --- |
| Trajni ID laboratorije | klijent salje svoj `id` i pregazi ili zauzme tudji ID | zahtev nema polje `id`; domen generise `Guid` | `PostLabs_WhenClientSendsOwnId_ServerIgnoresItAndAssignsNewId`, `PostLabs_WhenClientSetsIdCreatorOrStatus_StoredLabHasServerValues` |
| Autor i status | klijent salje `createdBy` ili `status` (i kao `CreatedBy`, `Status`) | autor iz `IIdentityContext`, status uvek `Draft`; proverava se i sacuvan zapis, ne samo odgovor | `PostLabs_WhenClientSetsIdCreatorOrStatus_StoredLabHasServerValues`, `PatchLabTitle_CannotChangeIdCreatorOrCourseThroughBody` |
| Pravo kreiranja | student kreira, ili nastavnik na tudjem kursu | uloga (ACC-05 + filter) i uloga na kursu (LAB-03) | `PostLabs_WhenStudentCreates_Returns403AndStoresNothing`, `PostLabs_WhenTeacherSwapsCourseId_Returns403AndStoresNothing` |
| Tudji nacrt (IDOR) | nastavnik cita ili menja tudju laboratoriju pogadjanjem ID-a | provera vlasnistva, 404 isti kao za nepostojecu | `GetLabById_WhenLabBelongsToAnotherTeacher_Returns404SameAsMissing`, `PatchLabTitle_ForeignLab_ReturnsSameResponseAsMissingAndKeepsTitle` |
| Interni detalji servera | odgovor otkriva tip izuzetka, stack trace, imena klasa, ID ili unos | fiksne poruke sa kodom; dozvoljena su samo poznata polja; `SafeErrors` | `ErrorResponses_DoNotRevealInternalDetailsOrInput`, `WhenStorageIsUnavailable_Returns500WithoutInternalDetails` |
| Integritet podataka | neispravan JSON, pogresan `Content-Type`, prazan ili predug naslov | rucno citanje tela, max 4 KB, validacija pre domena; izmena se ne upisuje | `PostLabs_WhenBodyIsMalformed_Returns400WithoutInternalDetails`, `PatchLabTitle_WhenBodyIsMalformed_Returns400AndKeepsTitle`, `PostLabs_WhenTitleIsTooLong_...` |
| Razvojni identitet | lazno `X-Test-User: <ID nastavnika>:Teacher` u aplikaciji | aplikacija koristi samo IDN sesiju; fake samo uz `Laboratories:UseTestIdentity=true` u Development-u | `TestUserHeaderWithoutSession_DoesNotGrantAccess`, `OutsideDevelopment_TestTeacherHeaderDoesNotGrantAccess`; rucno: korak 11 u "KT2: provera sa pravom prijavom" |

## Bezbednosni zahtevi

- **Provere na serveru:** svaka ruta ima `RequireAccess` i `RequireLabAccess` sa svojom radnjom (`laboratory.create`, `laboratory.read`, `laboratory.rename`). Provera prava ide pre citanja tela. Kurs i vlasnistvo se proveravaju u svakom slucaju upotrebe.
- **Validacija ulaza:** samo `application/json`, najvise 4 KB; neispravan JSON daje kontrolisan `400 INVALID_BODY` i u Development rezimu. Naslov je obavezan, najvise 200 znakova posle `Trim()`. `courseId` je obavezan pri kreiranju. ID iz putanje mora biti `Guid`, inace 404.
- **Osetljivi podaci:** odgovori o gresci imaju samo polja `code`, `message`, `type`, `title`, `status`, `traceId`, `correlationId`. Ne sadrze tip izuzetka, stack trace, imena klasa, ID iz zahteva ni poslati naslov. Log belezi ID laboratorije i autora, bez tajni.
- **Greske kao vrednosti (Result):** LAB-01 kod ne baca izuzetke. Neispravno telo vraca `BodyReadResult.Invalid`, neuspeh skladista `RepositoryResult` (500 sa `traceId`), a odsutan identitet `null` iz `CallerId`. Jedino `JsonException` iz `System.Text.Json` (nema metodu bez izuzetka) i izuzeci tudjih biblioteka u `SafeErrors` se hvataju i odmah pretvaraju u kontrolisan odgovor.
- **Ogranicenja (poznata):**
  - Identitet dolazi iz prave IDN sesije (PR #468). `X-Test-User` postoji samo za automatizovane testove i u aplikaciji ne daje pristup (provereno rucno, korak 11).
  - Test korisnik iz automatizovanih testova (npr. `marko`) se deterministicki mapira u `Guid` autora (`CallerId`). Pravi korisnicki ID iz sesije je vec `Guid` i koristi se direktno: `createdBy` je ID naloga.
  - Dva istovremena preimenovanja iste laboratorije: poslednji upis pobedjuje.

## KT2: provera toka kroz aplikaciju (razvojni identitet, 26. novembar)

Istorijski rezultat, pre povezivanja prave prijave (PR #468). Vazeci dokaz je u sekciji "KT2: provera sa pravom prijavom".

Provereno 26. novembra 2026. na lokalnom racunaru: backend `dotnet run --project backend/Platform.Api/Platform.Api.csproj --launch-profile Platform.Api` (Development, `http://localhost:5080`, bez baze, pa `InMemoryLaboratoryRepository`), frontend `npm run dev` iz `frontend/`, sa lokalnom probnom izmenom forme (izbor kursa i slanje `courseId`) koju sada u svom commitu radi Marija. Korisnik 1111 je nastavnik na demo kursu `aaaaaaaa-...`, 3333 nije nastavnik na tom kursu (demo podaci iz `Program.cs`).

| # | Korak | Kroz | Korisnik | Dobijeno |
| --- | --- | --- | --- | --- |
| 1 | kreiranje na "Demo kurs" | aplikacija (forma) | nastavnik 1111 | 201, ID `b0427232-f9f6-4d59-b97c-3deb1c729e65` |
| 2 | kreiranje na "Drugi demo kurs" | aplikacija | nastavnik 1111 | 403 |
| 3 | kreiranje | aplikacija | student | 403 sa ID-em zahteva |
| 4 | citanje laboratorije iz koraka 1 | HTTP (`curl.exe`) | 1111 | 200, isti `id`, `courseId`, naslov `lab01`, `createdBy` 1111, status `Draft` |
| 5 | citanje iste laboratorije | HTTP | 3333 kao Teacher | 404 `NOT_FOUND`, isto kao nepostojeca |
| 6 | promena naslova sa pokvarenim JSON-om (greska u PowerShell navodnicima) | HTTP | 1111 | 400 `INVALID_BODY`, bez detalja; naslov ostao `lab01` |
| 7 | promena naslova u "Promenjen naslov" | HTTP (`Invoke-RestMethod`) | 1111 | 200, isti `id`, novi naslov |
| 8 | ponovno citanje | HTTP | 1111 | 200, naslov "Promenjen naslov", `id`, kurs, autor i `createdAt` nepromenjeni |

**Zakljucak:** kreiranje, citanje i preimenovanje rade kroz pravi host, sa istim kodovima kao u testovima. Trajni ID je isti posle preimenovanja.

**Nalazi:**

- **Prava prijava tada nije bila povezana sa LAB modulom** (identitet iz razvojnog `X-Test-User` zaglavlja). Povezala ju je Natasa u PR-u #468; provera sa pravom prijavom je u sledecoj sekciji.
- **Citanje i preimenovanje tada nisu imali ekran.** Forma za promenu naslova je dodata kasnije (Marija).
- Kod `curl.exe` u PowerShell-u JSON telo se lako pokvari zbog navodnika. Za rucnu proveru je tada koriscen `Invoke-RestMethod`.

## KT2: provera sa pravom prijavom (5. decembar 2026)

Provereno 5. decembra 2026. na lokalnom racunaru, `main` na commitu `a6ab3c50`:

- PostgreSQL u Docker-u (`docker compose up -d db`), audit uloga (`scripts/audit/bootstrap-runtime.ps1`);
- API iz `backend/Platform.Api`: `dotnet run --urls http://localhost:5080` (Development; laboratorije u memoriji);
- frontend `npm run dev`, browser Firefox, `http://localhost:5173`;
- nalozi iz Development seed-a: teacher@example.com (nastavnik na demo kursu `aaaaaaaa-...`, prijava lozinkom i MFA kodom) i student@example.com (student na istom kursu).

Svi zahtevi su isli iz prijavljene aplikacije, sa kolacicem IDN sesije i CSRF tokenom (`/api/auth/csrf`). Kreiranje i citanje su pozvani iz konzole browsera na istoj stranici, a promena naslova kroz formu "Promena naslova".

| # | Korak | Kroz | Korisnik | Dobijeno |
| --- | --- | --- | --- | --- |
| 1 | prijava lozinkom i MFA kodom (TOTP) | aplikacija | nastavnik | prijavljen |
| 2 | kreiranje "KT2 prava prijava" na demo kursu | konzola (`POST /api/laboratories/`) | nastavnik | 201, `id` `08dc476f-7296-464e-9b37-6c9fca581aac`, status `Draft`, `createdBy` `44444444-...` (ID naloga iz sesije) |
| 3 | citanje | konzola (`GET`) | nastavnik | 200, isti podaci |
| 4 | promena naslova u "KT2 preimenovano" | forma "Promena naslova" | nastavnik | 200, "ID laboratorije je ostao isti" |
| 5 | ponovno citanje | konzola | nastavnik | 200, novi naslov; `id`, kurs, `createdBy` i `createdAt` nepromenjeni |
| 6 | kreiranje na kursu `bbbbbbbb-...` (ne predaje) | konzola | nastavnik | 403 `Access denied` |
| 7 | citanje laboratorije iz koraka 2 | konzola | student | 404 `NOT_FOUND` |
| 8 | promena naslova iste laboratorije | konzola (`PATCH`) | student | 404 `NOT_FOUND`, isto kao nepostojeca |
| 9 | kreiranje na demo kursu | konzola | student | 403 `Access denied` |
| 10 | citanje bez prijave | konzola | niko | 401, ProblemDetails sa `correlationId` |
| 11 | citanje bez prijave, sa `X-Test-User: 44444444-...:Teacher` | konzola | niko | 401, zaglavlje ne daje pristup |

**Zakljucak:** kreiranje, citanje i preimenovanje rade sa pravom prijavom. Autor je ID prijavljenog naloga, trajni ID ostaje isti posle preimenovanja, a odbijanja (403/404/401) imaju iste kodove i oblik kao u automatizovanim testovima, bez internih detalja. Automatizovano isto pokrivaju `LaboratoriesSessionHttpTests` (Natasa) i testovi iz ovog dokumenta.

**Nalazi:**

- Forma "Nova laboratorija" ucitava kurseve iz ACC-01 (tim 21, `ConnectionStrings__Team21`). Bez te baze prikazuje "Nije moguce ucitati kurseve" i ne dozvoljava slanje, pa je kreiranje uradjeno istim API pozivom iz prijavljene aplikacije.
- Bez podesene audit uloge prijava ne uspeva: sesija se napravi pa ponisti, jer `auth.login` ne moze da se zabelezi (namerno ponasanje IDN-a). Posle `bootstrap-runtime.ps1` prijava radi.
- Student sa pravom prijavom za promenu naslova dobija 404, ne 403: sesija nema globalnu ulogu, pa odluku donosi LAB-03 prema ulozi na kursu i vlasnistvu. 403 za platformsku ulogu Student postoji samo u test rezimu.
- 403 iz LAB-03 servisa nema `correlationId`, a 401 iz centralne provere ima. Ni jedan ne otkriva interne detalje.

## Dokaz rada

- **Fajlovi:**
  - `backend/Platform.Api/Modules/Laboratories/Api/LaboratoriesEndpoints.cs` (rute, citanje tela, `SafeErrors`)
  - `backend/Platform.Api/Modules/Laboratories/Api/LaboratoryContracts.cs` (zahtevi, odgovor, kodovi gresaka)
  - `backend/Platform.Api/Modules/Laboratories/Application/LaboratoryService.cs` (slucajevi upotrebe, kurs, vlasnistvo)
  - `backend/Platform.Api/Modules/Laboratories/Application/CallerId.cs`, `LabActions.cs`
  - `backend/Laboratories.Tests/LaboratoriesHttpTests.cs`, `LaboratoryServiceTests.cs`, `FakeAccessDecisionTests.cs`
- **Pokretanje testova** (iz korena repozitorijuma):

```powershell
dotnet test backend/Laboratories.Tests/Laboratories.Tests.csproj
```

Ostali test projekti u `SecurityLab.slnx` traze PostgreSQL i prolaze u CI-ju.

- **Kljucni testovi KT1:**

| Stavka | Test |
| --- | --- |
| POST uz proveru uloge nastavnika -> 201 + Id | `PostLabs_WhenTeacherCreates_Returns201WithServerIdAndLocation` |
| GET -> 200 ili 404 bez internih detalja | `GetLabById_WhenOwnerReads_Returns200WithSameData`, `GetLabById_WhenIdDoesNotExist_Returns404WithoutInternalDetails` |
| PATCH naslova, isti Id | `PatchLabTitle_WhenTeacherRenamesLab_UpdatesTitleAndKeepsSameId`, `PatchLabTitle_RenamedTwice_IdStaysTheSame` |
| student kreira -> 403 | `PostLabs_WhenStudentCreates_Returns403AndStoresNothing` |
| neispravan naslov -> 400 | `PostLabs_WhenTitleIsMissingOrBlank_Returns400AndStoresNothing`, `PostLabs_WhenTitleIsTooLong_Returns400AndStoresNothing` |

- **Kljucni testovi KT2:**

| Stavka iz zaduzenja | Test |
| --- | --- |
| klijent pri kreiranju ne moze da zada id, autora ili status | `PostLabs_WhenClientSetsIdCreatorOrStatus_StoredLabHasServerValues` (camelCase, PascalCase, `status` kao broj) |
| PATCH tudje laboratorije je odbijen (404, vidi obrazlozenje) | `PatchLabTitle_ForeignLab_ReturnsSameResponseAsMissingAndKeepsTitle` (drugi nastavnik, i na istom kursu) |
| neispravan JSON -> 400 | `PatchLabTitle_WhenBodyIsMalformed_Returns400AndKeepsTitle`, `PostLabs_WhenBodyIsMalformed_Returns400WithoutInternalDetails` |
| poruke 400/401/403/404 bez internih detalja | `ErrorResponses_DoNotRevealInternalDetailsOrInput` (8 scenarija) |
| oblik zahteva, odgovora i kodovi gresaka dogovoreni sa frontendom | sekcija "Ugovor zahteva i odgovora" |

- **Rucna demonstracija:** koraci iz sekcije "KT2: provera sa pravom prijavom" i README, sekcija "LAB module – running and demo". Primeri sa `X-Test-User` vise ne rade u aplikaciji (namerno, od PR-a #468); taj identitet koriste samo automatizovani testovi.

- **Sledeci koraci:** prava prijava (Natasa, PR #468), poruke za nove kodove i forma za promenu naslova (Marija) su uradjeni. Otvoreno van LAB-01 API-ja: forma za kreiranje zavisi od ACC-01 (tim 21) baze, a sadrzaj po jeziku (Lana) i objavljena revizija (REV) traze svoje baze.