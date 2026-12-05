# ASN-02 / ASN-07 — tehnički pregled za KT1 i KT2

Stanje provereno 09.11.2026. na grani `feature/ASN-02-ASN-07`, revizija `b7be493`. Pregled opisuje kod te revizije; implementacione veze u dijagramima ne znače da je svaka komponenta već dostupna kroz API. PR #166 je i dalje otvoren, nije spojen ni u ovu granu ni u `origin/main` (`dcfc388`); njegova zasebna grana dodaje status zaključavanja u listu dodela. *(Istorijski opis od 09.11.2026. PR #166 je u međuvremenu spojen u ovu granu, merge `de8a4826`; aktuelno stanje je u napomenama ispod i u odeljcima 6.1 i 7.)*

> **Ažurirano 04.12.2026. (ASN-02 API):** delovi o endpointu `GET /api/me/assignments` (pristup, odgovor, registracija, testovi) opisuju stanje grane `feature/ASN-02-ASN-07` posle PR-ova #454, #458 i #460. Ostali delovi, uključujući ASN-07, i dalje opisuju reviziju `b7be493`.

> **Ažurirano 05.12.2026. (ASN-07 bezbednost, Tim 16):** odeljak 6.1, poslednja rečenica odeljka 5 i stavke odeljka 7 označene sa „ASN-07 bezbednost“ opisuju stanje grane posle commit-ova `6b27cd22` (P1), `81506668` (P2), `696de8cc` (P4), `ac012daf` (integracioni testovi) i `eb1445c3` (P1b, jedinstveno odbijanje pri pokretanju). Završni bezbednosni pregled iste revizije: [ASN-07-final-security-audit.md](ASN-07-final-security-audit.md).

## 1. Pregled

ASN-02 omogućava prijavljenom studentu pregled dodeljenih zadataka. Trenutno radi tok React stranica → API → serversko filtriranje po aktivnim upisima, uz razvojne podatke u memoriji. ASN-07 modeluje uslov „zadatak X zahteva prethodno urađen Y“ i definiše šta se smatra urađenim zadatkom. Njegov domen, katalog veza i PostgreSQL adapter postoje, ali nisu povezani sa javnim API-jem niti pokretanjem pokušaja.

Obe komponente pripadaju [modularnom monolitu Security Lab](../ARCHITECTURE.md) i koriste ugovore za identitet, članstva, dodele i rezultate pokušaja. Prema [KT1 smernicama](../CHECKPOINT_1.md), početna implementacija može imati nezavršene integracije; ovde su one označene kao planirane.

## 2. Trenutna implementacija

### ASN-02 — pregled dodela

| Deo | Implementirano stanje |
|---|---|
| Servis | [`MyAssignmentsService`](../../backend/Platform.AssignmentOverview/Application/MyAssignmentsService.cs) implementira `IMyAssignmentsService`. Preko `IStudentCourseReader` dobija aktivne kurseve, a preko `IAssignmentRepository.GetForCoursesAsync` dodele. Ponovo odbacuje dodele tuđih kurseva čak i ako ih repozitorijum vrati. |
| API | [`MyAssignmentsEndpoints`](../../backend/Platform.Api/Endpoints/MyAssignmentsEndpoints.cs): `GET /api/me/assignments`, bez ulaznog ID-ja studenta. Ruta traži `RequireAccess("assignment.list.visible")`, a `IIdentityContext.Current` daje identitet iz proverene sesije. Neautentifikovan zahtev dobija `401`. Servisi vraćaju `OverviewResult` (result pattern, bez izuzetaka), a endpoint ishod mapira na `200`, `401` ili `503`. Neočekivan izuzetak servisa/čitača endpoint hvata i vraća isti kontrolisani `503 service_unavailable` bez detalja (fail-closed); detalj ide samo u log sa istim `correlationId`, a prekid zahteva (`OperationCanceledException`) se ne maskira. |
| Odgovor | `assignments` i `correlationId`; na ovoj reviziji stavka sadrži `assignmentId`, `courseId`, `publishedLabRevisionId`, `availableFromUtc`, `dueAtUtc`, `maxAttempts`. Bez upisa vraća se prazna lista. Endpoint postavlja `Cache-Control: no-store`. Stavka sadrži i `isLocked`, `missingAssignmentIds` (ASN-07) i `availability` (ASN-10, stabilne vrednosti `available`, `notYetAvailable`, `deadlinePassed`, `locked`, `archived`, `unavailable`). `correlationId` u telu je isti kao `X-Correlation-ID` header. |
| Frontend | [`MyAssignmentsPage`](../../frontend/src/pages/MyAssignmentsPage.tsx), ruta `/my-assignments` iza `ProtectedRoute` i [`getMyAssignments`](../../frontend/src/api/myAssignments.ts). Klijent proverava oblik odgovora, zadržava dozvoljena polja i prikazuje tabelu, prazno stanje ili grešku. Vreme prikazuje u lokalnoj zoni korisnika. |
| Registracija i podaci | [`AddMyAssignments`](../../backend/Platform.Api/Modules/MyAssignments/MyAssignmentsModule.cs) registruje servis; u Development režimu koristi `DevelopmentStudentCourseReader` i `DevelopmentAssignmentRepository`. Izvan njega registruje `UnavailableMyAssignmentsService` i `UnavailableAssignmentLockService`, koji bez izuzetka vraćaju ishod „nedostupno“; endpoint tada vraća `503 service_unavailable` bez podataka, a detalj ide samo u log. |

[`SessionCheckMiddleware`](../../backend/Platform.Api/Middleware/SessionCheckMiddleware.cs) proverava kolačić preko `ISessionManager`, a [`SessionIdentityContext`](../../backend/Platform.Identity/Services/Sessions/SessionIdentityContext.cs) čita potvrđeni identitet iz serverskog konteksta. `MfaPending` ne prolazi proveru endpointa. Parametar poput `?studentId=...` ne menja korisnika čije se dodele čitaju.

Ruta koristi `RequireAccess("assignment.list.visible")`, istu ACC-05 radnju kao lista `GET /api/assignments` (ASN-05). Radnja ima opseg `Authenticated` bez resursa: centralni Access middleware uzima subjekat iz sesije (`AssignmentSubjectProvider`) i bez aktivne sesije odbija zahtev sa `401` pre endpointa, uz log i audit zapis `access.denied` sa istim `correlationId`. Akcija `assignment.read.own` ima opseg `Course` sa resursom `assignment`, a ruta nema ID kursa, pa se ne koristi za listu. Pristup podacima ograničava filtriranje po kursevima na serveru. Frontend ne donosi odluke o pristupu. Ograničenja liste i produkcionih adaptera navedena su u odeljku 7.

### ASN-07 — preduslovi i pravilo „urađeno“

| Deo | Implementirano stanje |
|---|---|
| Model | [`AssignmentPrerequisite`](../../backend/Platform.AssignmentPrerequisites/Domain/AssignmentPrerequisite.cs) čuva kurs, zadatke X i Y, zahtev za završetak, autora veze i UTC vreme. Odbija nevalidne identifikatore, samoreferencu i nepoznat zahtev. |
| Katalog | [`AssignmentPrerequisiteCatalog`](../../backend/Platform.AssignmentPrerequisites/Application/AssignmentPrerequisiteCatalog.cs) nudi dodavanje, čitanje i uklanjanje. Pri dodavanju proverava postojanje oba zadatka i isti kurs preko `IAssignmentRepository`, zatim duplikate i cikluse kroz `PrerequisiteGraph`. |
| Odluka | [`CompletionPolicy`](../../backend/Platform.AssignmentPrerequisites/Domain/CompletionPolicy.cs) nudi `CountsAsDone`, `IsSatisfied` i `FindMissing`. Računa samo pokušaj odgovarajućeg studenta i zadatka, sa `AttemptState.Completed`, `EvaluationStatus.Completed` i ishodom `Passed`, odnosno `Partial` kada veza dozvoljava `PassedOrPartial`. |
| Skladišta | `IAssignmentPrerequisiteStore` ima implementacije `InMemoryAssignmentPrerequisiteStore` i `PostgresAssignmentPrerequisiteStore`. PostgreSQL adapter koristi EF Core. |
| Spoljni podaci | [`IAttemptOutcomeReader`](../../backend/Platform.AssignmentPrerequisites/Contracts/IAttemptOutcomeReader.cs) i `AttemptOutcomeSnapshot` definišu ugovor za ATT/EVAL. Stvarna implementacija čitača ne postoji na ovoj reviziji. |

Za ispunjen preduslov dovoljan je jedan odgovarajući uspešan pokušaj; kasniji neuspešan pokušaj ne poništava prethodni uspeh. Pokušaji drugih studenata ili zadataka ne računaju se. To je provereno na domenskim ulazima, bez javnog HTTP toka.

[`AddAssignmentPrerequisites`](../../backend/Platform.AssignmentPrerequisites/Composition/AssignmentPrerequisitesServiceCollectionExtensions.cs) postoji, ali ga [`Program.cs`](../../backend/Platform.Api/Program.cs) ne poziva, a [`Platform.Api.csproj`](../../backend/Platform.Api/Platform.Api.csproj) nema referencu na ovaj modul. Nema API-ja za upravljanje preduslovima ni autorizacije nastavnika u katalogu. PR #166 na zasebnoj grani dodaje server-side računanje `isLocked` i `missingAssignmentIds` u odgovoru liste, ali ta implementacija nije na ovoj reviziji niti na `origin/main`; aktuelni frontend i dalje nema prikaz tih polja. *(Zastarelo za `eb1445c3`: PR #166 je spojen, merge `de8a4826`, a `MyAssignmentsPage` prikazuje status; v. odeljak 7. Tvrdnja o `Program.cs` i dalje važi.)*

Status zaključavanja i serversko sprovođenje su odvojene stvari. PR #166 računa status za dodele koje su već u studentovoj listi i vraća bezbedan spisak vidljivih nedostajućih dodela. On ne dodaje proveru preduslova u `StartAttemptService` i ne uvodi javni start endpoint.

## 3. Dijagram arhitekture

Legenda: **puna strelica** označava postojeći poziv, ugovor ili adapter; **isprekidana strelica** označava planiranu integraciju. ASN-07 i servis starta postoje kao kod van javnog toka. Memorijske implementacije imaju eksplicitno naveden razvojni/testni obim. Status zaključavanja iz PR-a #166 nije deo prikazane revizije.

```mermaid
%%{init: {"htmlLabels": false, "flowchart": {"htmlLabels": false, "nodeSpacing": 25, "rankSpacing": 40, "wrappingWidth": 300}}}%%
flowchart TB
  UI["React / TypeScript<br/>MyAssignmentsPage + API klijent"]
  API["ASP.NET Core API<br/>MyAssignmentsEndpoints"]
  ID["Identity<br/>IIdentityContext + SessionManager"]
  SESS[("PostgreSQL<br/>identity.sessions")]
  ACCESS["Access (ACC-05)<br/>RequireAccess: assignment.list.visible"]

  subgraph OVERVIEW["ASN-02: Platform.AssignmentOverview"]
    LIST["IMyAssignmentsService<br/>MyAssignmentsService"]
    DEV[("IStudentCourseReader<br/>razvojni upisi u memoriji<br/>samo Development")]
  end

  subgraph ASSIGN["Platform.Assignments"]
    REPO[["IAssignmentRepository"]]
    START["StartAttemptService: van javnog API-ja<br/>IStartAttemptAuthorization<br/>IAttemptStore"]
  end
  ASSIGNDATA[("DevelopmentAssignmentRepository<br/>dodele u memoriji<br/>samo Development za ASN-02")]

  subgraph PRE["ASN-07: Platform.AssignmentPrerequisites — van javnog API-ja"]
    CAT["AssignmentPrerequisiteCatalog<br/>AssignmentPrerequisite + PrerequisiteGraph"]
    STORE["IAssignmentPrerequisiteStore<br/>PostgreSQL adapter / memorija za testove"]
    POLICY["CompletionPolicy<br/>implementirana odluka"]
    READER[["IAttemptOutcomeReader<br/>ugovor bez adaptera"]]
  end
  DB[("PostgreSQL<br/>assignment_prerequisites")]
  ATT["ATT/EVAL<br/>planirani izvor ishoda"]

  UI -->|"HTTP GET"| API
  API --> ID
  ID --> SESS
  API --> LIST
  LIST --> DEV
  LIST --> REPO
  REPO -->|"DI za ASN-02"| ASSIGNDATA
  API -->|"provera liste"| ACCESS
  API -. "API preduslova + Access" .-> CAT
  API -. "start endpoint" .-> START
  CAT --> REPO
  CAT --> STORE
  STORE -->|"EF Core + DbContext"| DB
  START --> REPO
  START -. "preduslovi" .-> STORE
  START -. "provera" .-> POLICY
  START -. "ishodi" .-> READER
  READER -. "ATT/EVAL adapter" .-> ATT
```

ASN-02 je povezan u [`Program.cs`](../../backend/Platform.Api/Program.cs) kroz `AddMyAssignments` i `MapMyAssignmentsEndpoints`. Zajednički `IAssignmentRepository` predstavlja ugovor: ASN-07 katalog ga u testovima koristi sa lažnim repozitorijumom, bez registracije u API-ju. Njegova veza na dijagramu ne znači da ASN-07 već koristi razvojni repozitorijum API-ja.

[`StartAttemptService`](../../backend/Platform.Assignments/Application/StartAttemptService.cs) trenutno proverava postojanje dodele, autorizaciju, dostupnost i ograničenje pokušaja preko svojih ugovora. Nema poziv preduslova ili `CompletionPolicy`. Isprekidane veze prikazuju predloženo mesto buduće integracije; izbor direktnog poziva ili obaveznog posrednog servisa tek treba usaglasiti.

## 4. Dijagram toka podataka (DFD)

Legenda: **puni tokovi** postoje u kodu; **isprekidani tokovi** su planirani. Tok ASN-07 validacije i skladištenja prikazuje pozive biblioteke i adaptera, dostupne za izolovano testiranje. Njegov HTTP ulaz još ne postoji na ovoj reviziji. PR #166 predstavlja zaseban, otvoren tok za dodavanje statusa zaključavanja u postojeći HTTP odgovor liste.

```mermaid
%%{init: {"htmlLabels": false, "flowchart": {"htmlLabels": false, "nodeSpacing": 25, "rankSpacing": 40, "wrappingWidth": 300}}}%%
flowchart LR
  subgraph CLIENT["Nepouzdan klijent"]
    STUDENT["Student"]
    WEB["React: Moji zadaci"]
    TEACHER["Nastavnik"]
  end

  subgraph SERVER["Serverska granica poverenja"]
    P1["P1 API liste + Identity<br/>GET /api/me/assignments<br/>sesija i identitet"]
    P2["P2 MyAssignmentsService<br/>kursevi + minimalni DTO"]
    D1[("D1 Aktivni upisi i dodele<br/>in-memory, samo Development")]
    ACCESS["Access: assignment.list.visible<br/>log + audit access.denied"]

    subgraph ISOLATED["ASN-07: bez HTTP ulaza"]
      CALLER["Testni pozivalac biblioteke"]
      P3["P3 Model + katalog<br/>validacija + store adapter"]
      D2[("D2 Metapodaci dodela<br/>IAssignmentRepository, test double")]
      D3[("D3 Preduslovi u memoriji<br/>testovi / razvoj")]
      P4["P4 CompletionPolicy<br/>implementirana domenska odluka"]
    end

    ADMIN["API preduslova (planirano)<br/>identitet + prava nastavnika"]
    START["Javni start (planirano)<br/>identitet, prava, preduslovi<br/>zatim StartAttemptService"]
    OUTCOMES["ATT/EVAL (planirano)<br/>IAttemptOutcomeReader"]
  end

  subgraph DATABASE["Granica baze: PostgreSQL"]
    SESS[("D4 identity.sessions")]
    PREDB[("D5 assignment_prerequisites<br/>tabela prerequisites")]
  end

  STUDENT <-->|"otvaranje / tabela ili greška"| WEB
  WEB <-->|"GET + kolačić /<br/>JSON ili 401 ili greška"| P1
  P1 <-->|"hash tokena /<br/>sesija ili odbijanje"| SESS
  P1 <-->|"ID iz sesije / filtrirana lista"| P2
  P2 <-->|"student i kursevi /<br/>aktivni upisi i dodele"| D1
  P1 <-->|"sesija / dozvola ili 401"| ACCESS

  CALLER <-->|"veza X zahteva Y /<br/>Added, odbijanje ili izuzetak"| P3
  P3 <-->|"ID-jevi / postojanje i kurs"| D2
  P3 <-->|"čitanje, upis, brisanje /<br/>veze i rezultat"| D3
  P3 <-->|"preko adaptera: podaci /<br/>veze i rezultat"| PREDB
  CALLER <-->|"student, preduslovi, ishodi /<br/>nedostajući preduslovi"| P4

  TEACHER <-.->|"veza / rezultat ili odbijanje"| ADMIN
  ADMIN <-.->|"autorizovana veza / rezultat"| P3
  STUDENT <-.->|"start / rezultat ili odbijanje"| START
  START <-.->|"preko store-a:<br/>zadatak / preduslovi"| PREDB
  START <-.->|"student i zadaci / ishodi"| OUTCOMES
  START <-.->|"student, preduslovi, ishodi /<br/>nedostajući preduslovi"| P4
```

Kod ASN-02, nepoznata/opozvana/istekla sesija ili čekanje na MFA dovode do `401` pre poziva servisa. Dodele tuđeg kursa se odbacuju na serveru. Izvan Development režima servisi vraćaju ishod „nedostupno“, a endpoint `503 service_unavailable` bez liste i bez detalja greške; to nije autorizacioni odgovor `403`. Svako odbijanje ostavlja trag u logu sa istim `correlationId` kao `X-Correlation-ID`, bez sesijskog tokena. PostgreSQL provera sesije pripada Identity modulu, dok ASN-02 upisi i dodele ostaju u memoriji.

Kod ASN-07, katalog vraća `AssignmentNotInCourse`, `Duplicate` ili `WouldCreateCycle` bez upisa; domen odbija samoreferencu i nevalidne ulaze izuzetkom. PostgreSQL adapter dodatno koristi ograničenja baze. Memorijsko i PostgreSQL skladište su alternative, a ne dvostruki upis. `CompletionPolicy` ne čita bazu samostalno: prima snapshot-e, proverava vlasništvo i vraća odluku bez studentskih odgovora.

Na ovoj reviziji planirani start mora pre kreiranja pokušaja odbiti neispunjene preduslove. PR #166 već ima izolovanu implementaciju računanja statusa zaključavanja za listu, ali nije spojen u ovu granu i ne sprovodi zabranu starta. HTTP ruta za start, statusi tog odbijanja i stvarni čitač ishoda još nisu definisani implementacijom. Nijedan tok skladišta ne vraća podatke direktno studentu.

## 5. Perzistencija

ASN-02 koristi [`DevelopmentAssignmentData`](../../backend/Platform.AssignmentOverview/Infrastructure/DevelopmentAssignmentData.cs): dva kursa razvojnog studenta i tri dodele, od kojih jedna pripada tuđem kursu. Podaci nemaju trajnu perzistenciju. PostgreSQL baza identiteta ne znači da su i upisi/dodele povezani sa bazom.

ASN-07 koristi EF entitet `AssignmentPrerequisiteRow`, [`AssignmentPrerequisiteConfiguration`](../../backend/Platform.AssignmentPrerequisites/Infrastructure/Persistence/AssignmentPrerequisiteConfiguration.cs) i [`AssignmentPrerequisitesDbContext`](../../backend/Platform.AssignmentPrerequisites/Infrastructure/Persistence/AssignmentPrerequisitesDbContext.cs). Migracija [`20261108162435_InitialAssignmentPrerequisites`](../../backend/Platform.AssignmentPrerequisites/Infrastructure/Persistence/Migrations/20261108162435_InitialAssignmentPrerequisites.cs) pravi tabelu `assignment_prerequisites.prerequisites`; istorija migracija je u istoj zasebnoj šemi.

| Ograničenje / podatak | Značenje |
|---|---|
| PK `(assignment_id, required_assignment_id)` | Jedna veza X → Y može postojati samo jednom. |
| CHECK ograničenja | Zabranjena samoreferenca; `completion_requirement` je 1 ili 2; format `course_id` je ograničen. |
| Obavezne kolone i indeksi | Kurs, autor i vreme veze; indeksi po `course_id` i `required_assignment_id`. Ne skladište se odgovori ni bodovi studenta. |
| Integritet prema dodelama | Nema stranog ključa ka tabeli dodela. Postojanje i pripadnost istom kursu proverava katalog. |

`AddAssignmentPrerequisites` zahteva connection string i registruje katalog, kontekst i PostgreSQL store, ali API ga još ne koristi. PostgreSQL store proverava duplikat i ciklus i upisuje vezu u jednoj transakciji, pod zaključavanjem kursa (`pg_advisory_xact_lock`); odbijen ili otkazan upis ne ostavlja red ni zaključan kurs, a istovremeni upisi ne ostavljaju ciklus (provereno nad pravom bazom, odeljak 6.1). Primena migracija pri pokretanju API-ja i registracija u `Program.cs` još nisu dogovorene. Uputstvo za zasebno pokretanje baze i migracije nalazi se u [dokumentu modela](ASN-07-prerequisite-model.md#pokretanje-i-demonstracija).

## 6. Verifikacija i testovi

Sledeći backend rezultati su **izvršeni lokalno 05.12.2026. na kodnoj reviziji `696de8cc`** (grana `feature/ASN-02-ASN-07`, stanje posle spajanja PR #543 i PR #166, bezbednosne dopune grupne vidljivosti pre provere preduslova i fail-closed testova zaključavanja), uz ASN-02 dopune istog dana: granični trenuci roka, kontrolisan `503` za neočekivan izuzetak čitača i HTTP dokaz grupne vidljivosti liste. Provera je u Debug konfiguraciji i sa pokrenutim Docker-om, pa su izvršeni i Testcontainers i PostgreSQL integracioni testovi. Prethodna provera od 09.11.2026. (revizija `f700550`) ostaje dostupna u Git istoriji ovog dokumenta. Brojevi u tabeli ispod važe za `696de8cc`; noviji rezultati (revizija `eb1445c3`) su u odeljku 6.1.

| Paket / izvor | Šta proverava | Dostupan rezultat |
|---|---|---|
| [`Platform.AssignmentOverview.Tests`](../../backend/Platform.AssignmentOverview.Tests/MyAssignmentsServiceTests.cs) | Sopstveni/tuđi kurs, dodatno filtriranje nepouzdanog rezultata repozitorijuma, prazan ID, arhivirane dodele, duplikati, rokovi (uključujući individualni i tačne granične trenutke roka i početka dostupnosti), grupe i fail-closed bez provere grupa; `AssignmentLockService` (PR #166); ASN-07 gate i guarded start (PR #543); P1/P2 bezbednosni testovi grupne vidljivosti na startu (`GuardedStartSecurityTests`); fail-closed ponašanje zaključavanja pri otkazu zavisnosti (`AssignmentLockServiceFailureTests`, commit `696de8cc`). | 05.12.2026: 77 prošlo, 0 neuspešnih. |
| [`Platform.MyAssignments.Tests`](../../backend/Platform.MyAssignments.Tests/) | HTTP tok, sesijski identitet, odbijene sesije/MFA, ignorisanje klijentskog ID-ja, polja odgovora i stabilne vrednosti `availability`, razvojni podaci, `503` izvan Development režima, isti `correlationId` u telu i headeru; prava prijava i odjava nad PostgreSQL-om (Testcontainers, PR #458); trag odbijenog zahteva u logu i auditu bez tokena (PR #460); izuzetak servisa daje kontrolisan `503` bez detalja; HTTP dokaz da se dodela tuđe grupe ne pojavljuje u odgovoru. | 05.12.2026: 36 prošlo, 0 neuspešnih (Debug; uz dostupan Docker izvršeni su i `MyAssignmentsRealSessionTests` nad Testcontainers PostgreSQL-om). |
| [`Platform.AssignmentPrerequisites.Tests`](../../backend/Platform.AssignmentPrerequisites.Tests/) | Model, graf, katalog, `CompletionPolicy`, EF model/migracija i pomoćno čitanje konfiguracije; zasebni PostgreSQL testovi. | 05.12.2026: 86 prošlo, 0 preskočeno, 0 neuspešnih (devet `PostgresStoreIntegrationTests` izvršeno nad jednokratnim lokalnim PostgreSQL kontejnerom). |
| [`myAssignments.test.tsx`](../../frontend/src/__tests__/myAssignments.test.tsx) | 10 Vitest slučajeva: zahtev bez ID-ja studenta, oblik i polja odgovora, lista/prazno stanje, 401/403, mrežna greška, tekstualni prikaz i vremenska zona. | Istorijski uspeh naveden u [frontend dokumentaciji](ASN-02-frontend.md#evidence-of-work). Ovde nije izvršeno: `frontend/node_modules` nije prisutan. |
| PR #166, grana `feature/ASN-07-locked-view` (spojena) | `AssignmentLockService`, `isLocked`, `missingAssignmentIds`, zaključavanje bez otkrivanja nevidljivih preduslova. | Spojen u ovu granu (merge `de8a4826`); testovi se sada izvršavaju u okviru `Platform.AssignmentOverview.Tests` (deo rezultata 77/77). |

API build je uspeo u prethodnoj proveri od 09.11.2026. Većina ASN-02 HTTP testova koristi testni `ISessionManager`; `MyAssignmentsRealSessionTests` koristi pravu prijavu, sesiju u PostgreSQL-u i odjavu (posle odjave ista sesija dobija `401`). Dodele su i dalje privremeni podaci, pa to nije dokaz toka nad trajnim dodelama. Frontend test za `403` proverava prikaz takvog odgovora, a ne postojanje `assignment.read.own` provere na serveru.

Devet [`PostgresStoreIntegrationTests`](../../backend/Platform.AssignmentPrerequisites.Tests/PostgresStoreIntegrationTests.cs) slučajeva pokriva trajnost, duplikat, samoreferencu, nevalidan zahtev, brisanje, ciklus i konkurentne upise. Setup ih preskače bez connection string-a ili dostupne baze, a uz bazu izvršava migraciju; preskakanje ne potvrđuje rad baze. 05.12.2026. svih devet je izvršeno i prolazi nad jednokratnim lokalnim kontejnerom (`postgres:17-alpine` na 127.0.0.1, nasumična lozinka važeća samo za taj run). Domenski test `AttemptOfAnotherStudent_DoesNotUnlock` postoji, ali nema HTTP testa koji dokazuje ASN-07 odbijanje ili dozvolu na javnoj putanji starta.

Za ponavljanje relevantnih backend provera iz korena repozitorijuma, uz već dostupne zavisnosti:

```powershell
dotnet test backend/Platform.AssignmentOverview.Tests --no-restore --configuration Debug --disable-build-servers
dotnet test backend/Platform.MyAssignments.Tests --no-restore --configuration Debug --disable-build-servers
dotnet test backend/Platform.AssignmentPrerequisites.Tests --no-restore --configuration Debug --disable-build-servers
```

`MyAssignmentsRealSessionTests` zahtevaju pokrenut Docker (Testcontainers sam podiže i ruši PostgreSQL). Za devet `PostgresStoreIntegrationTests` slučajeva potrebna je baza i `ConnectionStrings__Assignments` postavljen u istoj sesiji terminala — u suprotnom se tiho preskaču:

```powershell
$pw = -join ((1..32) | ForEach-Object { '{0:x2}' -f (Get-Random -Maximum 256) })
docker run -d --rm --name asn07-pg -p 127.0.0.1:55432:5432 -e POSTGRES_USER=asn07_test -e POSTGRES_DB=asn07 -e "POSTGRES_PASSWORD=$pw" postgres:17-alpine
Start-Sleep -Seconds 5  # baza mora da počne da prima konekcije
$env:ConnectionStrings__Assignments = "Host=127.0.0.1;Port=55432;Database=asn07;Username=asn07_test;Password=$pw"
dotnet test backend/Platform.AssignmentPrerequisites.Tests --no-restore --configuration Debug --disable-build-servers
docker rm --force asn07-pg
```

Za KT1 demonstraciju ASN-02 može se pratiti [postojeće uputstvo](ASN-02-frontend.md#evidence-of-work): na pripremljenoj razvojnoj instalaciji prijaviti studenta i otvoriti „Moji zadaci“. Očekuju se dve dodele, bez tuđeg kursa. ASN-07 se trenutno demonstrira izolovanim testovima modela/politike i, kada je baza pripremljena, testovima store-a.

### 6.1 ASN-07 bezbednosna verifikacija (Tim 16)

Oznake: **IMPLEMENTED** (kod postoji), **TESTED** (izvršen automatski test), **PARTIAL** (radi samo deo puta ili samo u Development režimu), **BLOCKED** (čeka drugi tim/člana), **PENDING TEAM DECISION** (potrebna odluka, kod se ne menja dok se ne dogovori).

| Pretnja | Kontrola | Testovi | Status |
|---|---|---|---|
| Student pri pokretanju pogađa ID-jeve i po odgovoru sazna da dodela postoji | `GuardedStartAttemptService` vraća isti `access_denied` (isti oblik: bez `AttemptId`, prazan `MissingAssignmentIds`) za nepostojeću dodelu, dodelu koju ne vidi (grupa, upis) i dodelu bez prava pokretanja; preduslovi, ishodi i `StartAttemptService` se tada ne pozivaju. `GET /api/assignments/{id}` (tim 13) zadržava svoj `404 not_found`. | `GuardedStartSecurityTests`: `Start_WhenStudentMayNotStartAssignment_ReturnsAccessDenied_WithoutPrerequisiteEvaluation` (4 slučaja), `Start_NonexistentHiddenAndUnauthorizedAssignments_GiveIdenticalDenial`; `GuardedStartAttemptServiceTests.Start_WhenAssignmentNotFound_ReturnsAccessDenied` | IMPLEMENTED (`eb1445c3`), TESTED (servis); HTTP: BLOCKED (nema rute) |
| Student van grupe ili kursa sazna preduslove dodele (P1) | vidljivost (ASN-05, `AssignmentLookupService`) pre gate-a; greška provere članstva je odbijanje; otkazivanje se prosleđuje | P1-T01…T07 u `GuardedStartSecurityTests` | IMPLEMENTED, TESTED |
| Odgovor otkrije ID-jeve skrivenih preduslova (P2) | zaključanost računa ceo skup preduslova; u odgovor idu samo ID-jevi iz studentove ASN-02 liste (isto pravilo kao `AssignmentLockService`); lista „nedostupna“ → nijedan ID, dodela ostaje zaključana; lista pukne → izuzetak, pokušaj se ne pravi | P2-T01…T06, P4-T05/T05b; HTTP: `RealPrerequisiteStore_LockedAssignmentIsLocked_AndHiddenPrerequisiteIsNotListed` | IMPLEMENTED, TESTED |
| Otkaz zavisnosti otključa dodelu ili napravi pokušaj (P4) | pokretanje: izuzeci zavisnosti prolaze netaknuti (fail closed), pokušaj se ne pravi, `null` ishodi znače „nije urađeno“; lista: pad skladišta preduslova ili čitača ishoda → `OverviewResult.Unavailable` → `503 service_unavailable` bez podataka, detalj samo u logu sa `correlationId` | `AssignmentLockServiceFailureTests`, P4-T01…T10; `MyAssignmentsLockIntegrationHttpTests` (pravi HTTP pipeline, pravo PostgreSQL skladište) | lista: TESTED (HTTP); pokretanje: TESTED (servis), HTTP mapiranje PENDING TEAM DECISION |
| Neispravan graf preduslova u bazi (ciklus, duplikat, samoreferenca, istovremeni upisi) | transakcija i zaključavanje kursa u `PostgresAssignmentPrerequisiteStore`, CHECK i PK u bazi | `PostgresStoreIntegrationTests` (Jovan), `CleanDatabaseMigrationTests`, `PostgresStoreFailureIntegrationTests` (otkazivanje, oslobađanje zaključavanja, tri istovremena upisa, nedostupna baza) | IMPLEMENTED, TESTED (prava baza) |
| Zaključana dodela se pokrene kroz javnu rutu (P3) | `GuardedStartAttemptService` | — | BLOCKED: ruta `POST /api/assignments/{id}/attempts` postoji samo na `main` i zove `StartAttemptService` direktno |

**Rezultati (lokalno, 05.12.2026., Debug, Docker pokrenut, završni pregled).** Revizija `eb1445c3` uz dva regresiona testa iz završnog pregleda: `Platform.AssignmentOverview.Tests` 83/83 (`StartCheck` 53/53), `Platform.MyAssignments.Tests` 41/41, `Platform.AssignmentPrerequisites.Tests` 95/95 sa 0 preskočenih (jednokratni `postgres:17-alpine` na nasumičnom portu na 127.0.0.1, nasumična lozinka, kontejner obrisan posle run-a; bez connection string-a isti projekat daje 86 prošlo i 9 preskočeno), `Platform.Tests` (filter `Assignments`, timovi 13 i 15) 172/172, ceo `Platform.Tests` 1048 prošlo i 33 preskočeno (preskočeni nisu ASN-02/ASN-07 i nisu analizirani), build `Platform.Api` bez grešaka i upozorenja. Ranije na istoj grani: `916972c2` + P1b pre commit-a 82/82 i 40/40; celina 5 (`ac012daf`) 95/95 PostgreSQL i 38/38 ASN-02 HTTP. Pre ispravke P1b novi testovi su pali (7 od 52 u `StartCheck`), što dokazuje da je razlika u kodovima postojala.

**Novi integracioni testovi (celina 5):** [`PostgresStoreFailureIntegrationTests`](../../backend/Platform.AssignmentPrerequisites.Tests/PostgresStoreFailureIntegrationTests.cs) i [`MyAssignmentsLockIntegrationHttpTests`](../../backend/Platform.MyAssignments.Tests/MyAssignmentsLockIntegrationHttpTests.cs). Oba sama podižu PostgreSQL kroz Testcontainers, pa se izvršavaju i u CI-ju (Docker postoji). Devet postojećih `PostgresStoreIntegrationTests` čita `ConnectionStrings__Assignments`; bez njega se preskaču (samostalni run: 86 prošlo, 9 preskočeno), a CI ga trenutno ne postavlja.

**CI (PR #535, GitHub Actions):** CI za `pull_request` gradi spoj grane sa `main` (`refs/pull/535/merge`), ne samu granu. Posao „Starter checks“ je pao za `696de8cc`, `c073235d` i `916972c2` (korak „Test backend solution with isolated Audit PostgreSQL“); logovi traže prijavu, pa su pojedinačni testovi utvrđeni lokalnom reprodukcijom: spoj `eb1445c3` sa lokalnom kopijom `origin/main` (`aad3480e`, `git merge-tree`, bez spajanja grane) daje u `Platform.MyAssignments.Tests` 32 prošlo i 8 palo, sve sa `AssignmentPortUnavailableException: Assignment port 'IDeadlineExtensionStore' is not available` (opis i vlasništvo u odeljku 7), dok `Platform.AssignmentOverview.Tests` na istom spoju prolazi 82/82. Pre commit-a `5e4b5bef` ta greška je davala `500`, posle njega kontrolisan `503`. Isti posao je pao i za `eb1445c3` (run `47550683343`, isti korak); da je uzrok isti, potvrđeno je samo lokalnom reprodukcijom, ne CI logom.

**Šta ovi testovi ne dokazuju:** atomičnost upisa pokušaja (ne postoji pravi `IAttemptStore`), ASN-07 na javnoj start ruti i rad sa produkcionim izvorima ishoda. Ceo CI nije proveren ovim run-om.

## 7. Trenutna ograničenja

- **ASN-02 podaci i filteri:** nema produkcionih adaptera za članstva/dodele (razvojni čitač i repozitorijum važe samo u Development režimu). Serverski filteri liste sada pokrivaju status (arhivirano otpada), rokove sa individualnim produženjem i tačnim graničnim trenucima, grupnu vidljivost (fail-closed bez provere grupa) i duplikate; bez produkcionih izvora podataka to je dokazano samo testovima iz odeljka 6.
- **Autorizacija:** lista koristi `assignment.list.visible` (bez resursa), ne `assignment.read.own`; katalog preduslova nema proveru prava nastavnika. `ProtectedRoute` i sakrivanje UI elemenata nisu serverska zaštita.
- **ASN-07 javni tok:** nema registracije modula, API-ja za preduslove, start endpointa koji koristi ASN-07 niti provere preduslova u `StartAttemptService`. Provera postoji u `GuardedStartAttemptService` (IMPLEMENTED, TESTED na nivou servisa), ali on nije registrovan u DI niti povezan sa rutom.
- **ATT/EVAL i integritet:** nedostaje stvarni `IAttemptOutcomeReader`; ostaju usaglašavanje važećeg rezultata pri ponovnoj evaluaciji i veza sa trajnim dodelama.
- **ASN-07 bezbednost — integracija (BLOCKED):** (1) ruta `POST /api/assignments/{id}/attempts` je na `main` i zove `StartAttemptService` direktno; treba je povezati sa `GuardedStartAttemptService` (tim 15 i Kristina). (2) Produkcioni `IAttemptStore` ne postoji (na `main` samo `UnavailableAttemptStore`), pa atomičnost limita i upisa pokušaja nije proverena. (3) Produkcioni `IAttemptOutcomeReader` ne postoji (samo Development i memorijski). (4) `AddAssignmentPrerequisites` i primenu migracija u okruženjima treba usaglasiti (Jovan i integracija API-ja).
- **ASN-07 bezbednost — HTTP mapiranje pokretanja (PENDING TEAM DECISION):** očekivano je isti `403 access_denied` za nepostojeću, skrivenu i nedozvoljenu dodelu, poseban odgovor za `prerequisite_not_met` (samo vidljivi ID-jevi), kontrolisan `503` za otkaz zavisnosti ASN-07 i nijedan pokušaj kad preduslov nije ispunjen. Pad baze preduslova kroz EF stiže kao `InvalidOperationException`; kontroler tima 15 na `main` sve takve izuzetke vraća kao `409 assignment_unavailable`, pa otkaz zavisnosti mora da se mapira pre tog `catch`-a, da ne izgleda kao obična poslovna odluka.
- **ASN-07 bezbednost — dizajn (PENDING TEAM DECISION):** (1) svako odbijeno pokretanje zbog preduslova jednom učitava celu studentovu ASN-02 listu da bi odredilo koje ID-jeve sme da prikaže; to je prihvaćen kompromis (dodatna obrada i dodatna zavisnost), a ne greška. (2) Pravilo O7 ([model](ASN-07-prerequisite-model.md)): neurađen preduslov koji je kasnije arhiviran trajno drži zavisnu dodelu zaključanom dok nastavnik ne ukloni vezu; arhivirana dodela nije u studentovoj listi, pa student ne vidi koji preduslov fali, a upozorenje nastavniku (ASN-13) je samo planirano. (3) Odgovor na odbijen pristup ne sme da otkrije postojanje dodele; to važi i za buduće HTTP mapiranje.
- **ASN-02 / ASN-06 — spoj sa `main` (potvrđen integracioni defekt, HIGH za dostupnost liste, ne za poverljivost):** `MyAssignmentsService` prima `IDeadlineExtensionStore` kao opcionu zavisnost i čita individualni rok za svaku dodelu. Na `main` tim 15 (`AddAssignmentCommands`) registruje `UnavailableDeadlineExtensionStore` u svim okruženjima, a njegov `GetAsync` uvek baca izuzetak. Posle spajanja `GET /api/me/assignments` zato nikad ne vraća listu (sada `503`, ranije `500`), a CI za PR #535 pada. Ponašanje je fail-closed (bez podataka i detalja, test `MyAssignmentsDeadlineStoreUnavailableHttpTests`), ali funkcija ne radi. Rešenje je na granici timova i nije menjano bez dogovora: pravo `IDeadlineExtensionStore` (tim 15, član 1 — baza), ili dogovor da lista bez dostupnog skladišta rokova prikazuje opšti rok ili da Development registruje razvojno skladište (tim 15 i ASN-02: Lazar Mitrović, API; Danica Nikolić, filtriranje).
- **Frontend i potvrda rada:** PR #166 je spojen u ovu granu i server vraća `isLocked` i `missingAssignmentIds`, a `MyAssignmentsPage` prikazuje status zaključavanja. I dalje ne postoji dokaz celog ASN-07 end-to-end toka, jer javni start endpoint nije povezan sa gate-om; PostgreSQL testovi su izvršeni 05.12.2026. (v. odeljak 6).

## 8. Planirani rad — KT2

**Zvanični tehnički zahtevi** iz [CHECKPOINT_2.md](../CHECKPOINT_2.md) obuhvataju dovršenje dodeljene komponente prema specifikaciji, demonstraciju funkcionalnog toka i integracija, pozitivne i negativne testove sa serverskom autorizacijom/validacijom, objašnjenje koda, dizajna i testova, ažurne dijagrame i uputstva za pokretanje, kao i zaštitu tajni i stvarnih studentskih odgovora u logovima i Git istoriji. Sledeći koraci su predloženi tehnički plan za ASN-02/ASN-07, a ne dodatni zvanični kriterijumi.

| Oblast | Predloženo dovršavanje |
|---|---|
| ASN-02 integracije | Povezati stvarna članstva i trajne dodele kroz postojeće ugovore; usaglasiti identifikatore kursa i Access kontekst liste. |
| Serverska pravila liste | Dodati filtere dostupnosti/statusa, uz individualni rok, grupe i uklanjanje duplikata prema dogovorenom obimu. |
| ASN-07 start | Uvesti obaveznu proveru preduslova pre `TryStartAsync`, povezati je sa javnim endpointom i DI konfiguracijom tako da javna putanja ne može da je zaobiđe. Identitet uzimati iz serverske sesije. |
| Podaci i upravljanje | Implementirati ATT/EVAL čitač važećih ishoda; povezati PostgreSQL store; dodati autorizovan API za preduslove i odgovarajući audit. Rešiti konkurentne izmene grafa i referencijalni integritet. |
| Frontend | Preuzeti `isLocked` i bezbedan `missingAssignmentIds` kada PR #166 bude integrisan i prikazati status; dodati pokretanje pokušaja, nazive kursa/laboratorije i odgovarajuću vremensku zonu. Ne otkrivati nedostupne zadatke kroz razloge zaključavanja. |
| Integracioni testovi | Dokazati odbijanje direktnog start zahteva bez preduslova, nevaženje tuđeg uspešnog pokušaja, dozvolu za sopstveni ispunjen preduslov i da odbijanje ne kreira pokušaj. Dodati testove autorizacije, nedostupnih provajdera, trajnosti i konkurentnih upisa. |
| Dokumentacija | Ažurirati oba dijagrama, ograničenja, rezultate provera i demonstraciju prema stvarno povezanoj implementaciji. |

Detalji postojećih delova: [ASN-02 filtriranje](ASN-02-filtering.md), [ASN-02 frontend](ASN-02-frontend.md), [ASN-07 model](ASN-07-prerequisite-model.md), kao i PR [#166 — prikaz „zaključano“](https://github.com/owlCoder/security-lab/pull/166) (u međuvremenu spojen, merge `de8a4826`). Kratke beleške za odbranu KT2 i matrica pretnja–kontrola–test: [ASN-07-final-security-audit.md](ASN-07-final-security-audit.md), odeljci 5 i 11. Ovaj zajednički pregled dopunjuje njihove dijagrame i tehničke dokaze.
