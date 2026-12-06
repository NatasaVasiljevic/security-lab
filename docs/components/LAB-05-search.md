# Komponenta projekta: LAB-05, pretraga i filtriranje laboratorija

**Tim:** 19

**Aktuelno:** pretraga i opcije oznaka koriste postojeće članstvo na sačuvanom kursu i `LabOpenPolicy`, uz `laboratory.read`. Raniji datirani zapisi o ograničenju „samo autor” opisuju stanje pre ove integracije.

**Student:** Zorana Jošić PR57/2023

**Kanonski PR:** [#147](https://github.com/owlCoder/security-lab/pull/147), grana `feature/search-filter`, po odluci tima. Osnovnu pretragu po nazivu i bezbedne rezultate iz [#101](https://github.com/owlCoder/security-lab/pull/101) implementirala je Zorana Jošić (`@zoranajosic`); kombinovanje/reset filtera i dalju integraciju Milija Jovanović (`@milijajovanovic`). Sva četiri commita iz #101 već su sačuvana u istoriji #147, uključujući `59cbb4d` i `1ae3229`, pa nije potreban novi cherry-pick. Istorija obuhvata i doprinose `@AlexandarsForce`, `@ivanaradovanovic912-pixel` i `@igorcizik`.

**Zahtevi iz specifikacije:** LAB-05 (Pretraga i filtriranje, nivo J). Kriterijum prihvatanja: *„Rezultati poštuju prava pristupa korisnika.”* Ovaj deo pokriva dve korisničke priče iz LAB-05:

- *„Kao korisnik, želim da pretražujem laboratorije po nazivu ili delu naziva, kako bih lakše pronašao vežbu.”*
- *„Kao korisnik, želim da u rezultatima pretrage vidim samo laboratorije kojima imam pravo pristupa.”* (Bezbedan pristup rezultatima pretrage)

Zajednički zahtevi koje deo pokriva: SEC-01 (serverska autorizacija, nema IDOR-a kroz pretragu), SEC-05 (validacija ulaza i bezbedan prikaz teksta), LAB-04 (student ne vidi nacrt, ni kroz pretragu), ACC-05 (podrazumevano odbijanje nepoznate radnje), OPS-02 (pozitivni i negativni automatski testovi), OPS-07 (pristupačnost i poruke o grešci bez tajni).

**Grane:** `feature/LAB-05-search-by-name` (pretraga po nazivu), `feature/LAB-05-secure-search-results` (bezbedan pristup rezultatima, nastavlja se na prethodnu)

## Odgovornosti i granice

- **Procesi i scenariji:**
  - Korisnik unese naziv ili deo naziva: `GET /api/laboratories/search?q=<tekst>` (isto i preko aliasa `/api/labs/search`).
  - Server vraća `200 { "items": [...], "truncated": false }`. Stavka sadrži samo ono što je potrebno za prikaz rezultata: `id`, `title`, `status`, `createdAt`. Interni ID autora (`createdBy`) se ne šalje u rezultatima pretrage. Odgovor ima `Cache-Control: no-store`, pa ga browser i proxy ne čuvaju.
  - Poređenje ne razlikuje velika i mala slova, kvačice (`sifr` nalazi „Šifrovanje”, `kljuc` nalazi „ključevi”, `đ` = `d`) ni višestruke razmake. Upit se traži kao podniz naziva (deo naziva), a ne kao šablon: `%`, `*` i `' OR '1'='1` su običan tekst.
  - Redosled: prvo nazivi koji počinju upitom, zatim abecedno; najviše 50 rezultata (`truncated: true` kad ih ima više).
  - Frontend: panel „Pretraga laboratorija” (oznaka LAB-05) u `LabsSection`, ispod forme za kreiranje i prikaza.
- **Proširenje LAB-05:** kombinovanje postojeće težine, tipa i oznaka, uklanjanje pojedinačnih izbora i reset svih filtera opisani su u [LAB-05-filtering.md](LAB-05-filtering.md). Tekst naziva je sada opcion: prazan upit vraća dostupne laboratorije koje zadovoljavaju izabrane filtere, a bez filtera sve dostupne laboratorije, uz isti limit rezultata.
- **Granica odgovornosti:** LAB-02 definiše i čuva osobine; LAB-05 ih čita preko užeg ugovora `ILaboratoryMetadataReader.GetAsync`, koji nasleđuje postojeći `ILaboratoryMetadataStore`. Model, enum vrednosti i migracije LAB-02 ostaju isti. Raniji primeri i rezultati testova u ovom dokumentu opisuju prethodne faze pretrage po nazivu; aktuelni ugovor za opcioni naziv i filtere je u povezanom dokumentu.
- **Ugovori sa drugim delovima:**

| Veza | Svrha | Stanje |
| --- | --- | --- |
| `IIdentityContext` (lokalni port LAB modula) | ko je pozivalac | razvoj: `FakeIdentityContext` (`X-Test-User`); van Development-a `AnonymousIdentityContext` |
| `IAccessDecision` (lokalni port LAB modula) | (1) sme li se pretraga pozvati: radnja `laboratory.search`; (2) sme li pozivalac da čita **svaku konkretnu** laboratoriju: radnja `laboratory.read` sa ID-em laboratorije | razvoj: `FakeAccessDecision`; van Development-a `DenyAllAccessDecision`. Planiran adapter na `Platform.Access` (predlog u `LAB-01-LAB-07.md`) |
| `ICourseMembership` + `LabOpenPolicy` (postojeći ugovori) | isto pravilo konteksta kursa kao pri otvaranju laboratorije | LAB-05 čita članstvo za sačuvani `CourseId`, primenjuje postojeću odluku i dodatno proverava `laboratory.read`; ne menja pravila članstva |
| `ILaboratoryListing.ListAsync` | izvor laboratorija za pretragu | uži ugovor koji nasleđuje `ILaboratoryRepository`; DI prosleđuje postojeći adapter |
| Frontend `api/labs.ts` → `searchLabs` | jedino mesto za poziv pretrage | prevodi `INVALID_QUERY`, 401, 403 i greške mreže u naše poruke |

- **Stanje implementacije:** endpoint, servis, pravila upita, frontend panel i testovi su implementirani. Pretraga se radi u servisu nad `ListAsync` (dovoljno za KT1). Spuštanje upita u bazu je naredni korak koji zahteva dogovor sa timom za skladište, a provera prava po laboratoriji ostaje u servisu.

## Podela odgovornosti i obrazac rezultata

`LaboratorySearchEndpoints` vezuje parametre zahteva i prevodi rezultate u HTTP odgovore. `LaboratorySearchService` poredi nazive, primenjuje filtere, rangira rezultate i ograničava njihov broj. `LaboratorySearchOptionsService` zasebno sastavlja ponuđene vrednosti filtera. Oba servisa koriste `LaboratorySearchAccess` za proveru radnji i izbor dostupnih laboratorija, uz zajednički `LaboratoryReadAccess` za članstvo i objavljenost. `LabSearchFilterCatalog` objedinjuje definicije parametara, pravila podudaranja i izvore opcija.

Ova podela razdvaja razloge za izmenu klasa (SRP), omogućava dodavanje definicije filtera bez novih grana u servisima (OCP) i sužava potrebne ugovore na čitanje (ISP). Zavisnosti se prosleđuju kroz konstruktore i DI registraciju (DIP). Postojeći adapteri ostaju upotrebljivi kroz uže ugovore; test zamene poštuju iste ishode (LSP).

Po uzoru na IDN-05, asinhrone operacije koriste postojeći `PersistenceOperation` da završetak zavisnosti prevedu u eksplicitan rezultat. `LabTitleSearch.TryFold` vraća `false` za `null`, neuparene UTF-16 surrogate ili U+FFFE. Odsutan ili prazan `q` ostaje dozvoljen na nivou pretrage; neispravan neprazan upit daje `InvalidQuery`, a neispravan naslov iz izvora `Unavailable`.

| Rezultat | HTTP ponašanje |
| --- | --- |
| `Ok` | `200` sa rezultatima ili opcijama |
| `InvalidQuery` | `400 INVALID_QUERY` |
| `Unauthenticated` / `Forbidden` | `401` / `403` |
| `FiltersUnavailable` | `503 FILTERS_UNAVAILABLE` za zahtev sa filterima bez izvora metapodataka |
| `Unavailable` | Generički `500` sa `traceId`, bez delimičnih rezultata i internih detalja |
| `Canceled` | `499`, bez delimičnih rezultata; kod prekinute veze klijent možda neće primiti odgovor |

Spoljna biblioteka i dalje može da baci izuzetak; aplikaciona granica ga pretvara u neuspešan rezultat. Trenutno se za taj neuspeh loguju generička poruka i `traceId`, bez izvornog izuzetka, što ograničava dijagnostiku.

## Razvojni demo pretrage

Standardni `Platform.Api` launch profil uključuje `LabSearchDemo:Enabled`. Kada se koristi postojeće memorijsko `ILaboratoryRepository` skladište u Development okruženju, LAB-05 dodaje dva demo nacrta:

- `55555555-5555-5555-5555-555555555555` — „Provera integriteta preuzetog fajla”, sa istim ID-em, kursom, autorom i naslovom kao postojeći LabVisibility demo nacrt.
- `66666666-6666-6666-6666-666666666666` — „LAB-05: Pretraga i kontrola pristupa”, zaseban primer za LAB-05.

Oba pripadaju postojećem demo kursu `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa` i nastavniku `11111111-1111-1111-1111-111111111111`. Izbor „marko – Nastavnik” sada šalje taj identifikator, a „ana – Student” identifikator postojećeg demo studenta `22222222-2222-2222-2222-222222222222`. Ne dodaju se nova članstva niti menjaju politike pristupa.

Pokretanje API-ja iz korena repozitorijuma:

```powershell
dotnet run --project backend/Platform.Api --configuration Release --launch-profile Platform.Api
```

Frontend se pokreće u drugom terminalu iz `frontend` direktorijuma komandom `npm run dev`. U panelu „Pretraga laboratorija” izabrati nastavnika i pretražiti prazan naziv, `integriteta` ili `LAB-05`. Nastavnik nalazi dva nacrta bez upita; student ih ne vidi prema postojećem `laboratory.read` pravilu; anonimni zahtev dobija 401. Promena korisnika uklanja prethodne rezultate.

Demo se može isključiti sa `LabSearchDemo:Enabled=false` (npr. argument `--LabSearchDemo:Enabled=false`). Bez launch profila zastavica je podrazumevano isključena, pa test hostovi i CI ne dobijaju nenaručene demo podatke. Seed ne prepisuje postojeće laboratorije sa istim ID-em, ne koristi PostgreSQL i nikada ne radi van Development okruženja.

Objavljena LabVisibility laboratorija `4444…` nije kopirana kao nacrt: postojeći LAB-01 `LabStatus` podržava samo `Draft` i `Archived`, pa bi takvo mapiranje bilo netačno. Ovde nisu prošireni životni ciklus, prava pristupa ni metadata skladište LAB-02; bez metadata konfiguracije filteri po osobinama i dalje ostaju nedostupni.

Nesklad starog `marko`/`ana` identifikatora i GUID članstava je razvojna integraciona zavisnost postojećih komponenti. LAB-05 je usklađuje radi demonstracije pretrage. Zaseban problem forme za kreiranje koja još ne šalje `courseId` već je evidentiran u [LAB-03 dokumentaciji](LAB-03.md); ovaj zahvat ne menja LAB-01/LAB-03 kreiranje.

## Matrica odluka o pristupu (Subject – Action – Resource)

| Subjekat | Radnja | Resurs | Odluka |
| --- | --- | --- | --- |
| anoniman / neispravno `X-Test-User` / više zaglavlja | `laboratory.search` | pretraga | Deny, 401 (pre servisa) |
| Student, Nastavnik, Asistent, Administrator | `laboratory.search` | pretraga | Allow: poziv je dozvoljen, ali rezultat se filtrira po laboratoriji |
| Nastavnik na kursu i autor, uključujući platformsku ulogu `Student` | `laboratory.read` | sopstvena laboratorija | u rezultatu, ako naziv odgovara upitu |
| Autor bez članstva na kursu / laboratorija bez kursa | `laboratory.read` | sopstvena laboratorija | nije u rezultatu; njene oznake nisu u opcijama filtera |
| Nastavnik, nije autor | `laboratory.read` | tuđa laboratorija | nije u rezultatu (ni naslov ni ID se ne pojavljuju) |
| Student na kursu laboratorije | `laboratory.read` | objavljena laboratorija | u rezultatu sa objavljenim naslovom i statusom `Published`, ako objavljeni naslov odgovara upitu |
| Student na kursu laboratorije | `laboratory.read` | nacrt ili arhivirana laboratorija | nije u rezultatu; njene oznake nisu u opcijama filtera |
| Asistent, Administrator (i kad je ista osoba autor) | `laboratory.read` | nacrt | nije u rezultatu; tehnička uloga ne daje automatski pristup sadržaju (specifikacija, pogl. 2) |
| bilo ko, posle oduzimanja prava | `laboratory.read` | ta laboratorija | u sledećoj pretrazi više nije u rezultatu; prava se proveravaju u svakom zahtevu |
| bilo ko, van Development okruženja | bilo koja | bilo koji | Deny, 401 |

Ključno pravilo: **laboratorija je u rezultatu pretrage samo ako bi je isti korisnik mogao i da otvori preko `GET /api/laboratories/{id}`.** Zato pretraga koristi postojeće `ICourseMembership` i `LabOpenPolicy`, uz radnju `laboratory.read`. Ista provera se primenjuje pre čitanja oznaka za opcije filtera. To proveravaju `Search_EveryResultCanBeOpenedBySameCaller` i testovi oduzimanja članstva.

## Dijagram arhitekture

Prikaz je usmeren na osnovnu arhitekturu pretrage. Puna strelica označava postojeću vezu, isprekidana planirani adapter za lokalni LAB port. Dijagrami su zadržani iz prethodne verzije i još prikazuju stare nazive `SafeErrors`, `Fold` i šire skladišne ugovore. Aktuelna podela i obrada rezultata opisane su u odeljku „Podela odgovornosti i obrazac rezultata“.

```mermaid
flowchart TB
  subgraph FE["frontend/src (React / TypeScript)"]
    SEC["LabsSection"] --> PICK["TestUserPicker (FAKE)"]
    SEC --> SEARCH["LabSearch (LAB-05)<br/>forma role=search, lista rezultata"]
    SEARCH --> API["api/labs.ts: searchLabs()<br/>URLSearchParams, poznati kodovi grešaka"]
  end

  API -->|"GET /api/laboratories/search"| ROUTES

  subgraph BE["Platform.Api / Modules/Laboratories"]
    ROUTES["LaboratoriesEndpoints<br/>GET /search (i /api/labs/search)"]
    SAFE["SafeErrors<br/>genericki 500 + traceId"]
    FILTER["AccessCheckFilter<br/>RequireLabAccess(laboratory.search): 401/403"]
    QUERY["Čitanje opcionog q i filtera<br/>400 za neispravne parametre"]
    SVC["LaboratorySearchService<br/>provera prava po laboratoriji, poređenje, redosled, limit 50"]
    TERM["LabTitleSearch<br/>validacija upita, Fold: mala slova, bez kvačica"]
    VIS["LabOpenPolicy + ICourseMembership<br/>(postojeće pravilo otvaranja)"]
    REPO[["ILaboratoryRepository.ListAsync"]]

    ROUTES --> SAFE --> FILTER --> QUERY --> SVC
    SVC --> TERM
    SVC --> VIS
    SVC --> REPO
  end

  FILTER --> IDC["IIdentityContext<br/>Development: Fake / ostalo: Anonymous"]
  FILTER --> ACD["IAccessDecision<br/>Development: Fake / ostalo: DenyAll"]
  SVC -->|"laboratory.read za svaku laboratoriju"| ACD
  REPO --> MEM[("InMemoryLaboratoryRepository")]
  REPO --> PG[("PostgresLaboratoryRepository<br/>ako postoji ConnectionStrings:Authoring")]
  ACD -.-> ACC["Platform.Access (planiran adapter)"]
  VIS --> COURSE["Postojeći ugovor za članstvo na kursu"]
```

## DFD sa granicom poverenja klijent–server

Ulaz i izlaz predstavljaju isti klijent pretrage. Oznake P i D označavaju procese i logička skladišta.

```mermaid
flowchart TB
  C["Klijent pretrage · zahtev<br/>LabSearch / api/labs.ts"]
  R["Klijent pretrage · odgovor"]

  subgraph SERVER["Serverska granica poverenja · LAB-05"]
    P1(["P1 · Proveri identitet<br/>i laboratory.search"])
    P2(["P2 · Validiraj i normalizuj kriterijume<br/>Proveri dostupnost aktivnih filtera"])
    P3(["P3 · Utvrdi vidljivost po laboratoriji<br/>laboratory.read i LabOpenPolicy"])
    P4(["P4 · Uporedi naziv<br/>i primeni aktivne LAB-02 filtere"])
    P5(["P5 · Sortiraj i pripremi odgovor<br/>Najviše 50 stavki"])
    D1[("D1 · Laboratorije<br/>ILaboratoryRepository")]
    D2[("D2 · LAB-02 metapodaci<br/>ILaboratoryMetadataStore")]
    D3[("D3 · Serverski log pretrage")]

    P1 -->|"Identitet pozivaoca i parametri zahteva"| P2
    P1 -->|"Odbijanje: radnja, korisnik i razlog"| D3
    P2 -->|"Identitet, ključ naziva i validirani filteri"| P3
    D1 -->|"Zapisi laboratorija iz ListAsync"| P3
    P3 -->|"Dostupne laboratorije, kriterijumi i ID pozivaoca"| P4
    P4 -->|"ID dostupne laboratorije čiji naziv odgovara (uz aktivne filtere)"| D2
    D2 -->|"Težina, tip i oznake, ako postoje"| P4
    P4 -->|"Pogoci, ključ naziva i ID pozivaoca"| P5
    P5 -->|"ID pozivaoca, dužina ključa, broj rezultata i truncated"| D3
  end

  C -->|"GET /search · opcioni q, difficulty, type, tag i ulaz identiteta"| P1
  P1 -->|"401 ili 403 · odbijanje"| R
  P2 -->|"400 INVALID_QUERY ili<br/>503 FILTERS_UNAVAILABLE"| R
  P5 -->|"200 · items, truncated"| R

  style SERVER fill:none,stroke:#64748b,stroke-dasharray:6 4
```

Parametri zahteva i razvojni ulaz identiteta (`X-Test-User` u Development-u) proveravaju se na serveru. P3 koristi sačuvani kurs, `ICourseMembership` i, za studenta, objavljeni sadržaj iz `ILabPublicContentReader`. Do poređenja naziva i čitanja metapodataka stižu samo laboratorije koje je korisniku dozvoljeno da čita.

P4 čita LAB-02 metapodatke samo uz aktivan filter po težini, tipu ili oznaci, i to tek kada i naziv zadovolji kriterijum. Bez konfigurisanog skladišta takav zahtev dobija `503 FILTERS_UNAVAILABLE`, a osnovna pretraga ostaje dostupna. Zaseban tok za `GET /search/filters` prikazan je u [LAB-05-filtering.md](LAB-05-filtering.md#dfd-pretraga-opcije-i-provera-pristupa).

P1 pre vraćanja `401` ili `403` beleži radnju, korisnika i razlog odbijanja u serverski log. Kod neočekivanog neuspeha granica `LaboratorySearchEndpoints` prevodi rezultat u generički `500` sa `traceId`. LAB-05 rute imaju svoj filter za završetak operacije, dok `SafeErrors` ostaje na ostalim LAB rutama. Tekst upita nije u odgovoru o grešci ni u logu pretrage.

## Model pretnji: imovina → zloupotreba → kontrola → test

| Imovina | Moguća zloupotreba | Kontrola | Test |
| --- | --- | --- | --- |
| Tuđi nacrti (naslov, ID) | nastavnik pretragom „prelista” tuđe laboratorije (IDOR preko liste) | `LabOpenPolicy`, članstvo i `laboratory.read` pre poređenja | `Search_DoesNotReturnLabsOfAnotherTeacher` (HTTP i servis) |
| Nacrti pred studentima (LAB-04) | student pretragom otkrije nacrt | student može da pronađe samo objavljeni naslov laboratorije koju sme da otvori | `Search_WhenStudentSearches_DoesNotSeeDrafts`, `Search_WhenStudentIsEnrolled_ReturnsOnlyPublishedCourseLabWithPublicTitle` |
| Doslednost prava | pretraga pokaže nešto što se ne može otvoriti | zajedničko pravilo vidljivosti i ista radnja čitanja | `Search_EveryResultCanBeOpenedBySameCaller`, `Search_ChecksReadPermissionForEachLaboratory` |
| Razvojni identitet | `X-Test-User: marko:Teacher` u produkciji | fake samo u Development-u; drugde `Anonymous` + `DenyAll` | `OutsideDevelopment_TestTeacherHeaderDoesNotGrantSearch` |
| Integritet upita | Više vrednosti za `q`, nepoznati parametri, predug upit ili kontrolni znakovi | `q` je opcion i može biti prazan. Neprazan tekst ima do 200 znakova posle `Trim()`, a filteri koriste dozvoljene parametre i vrednosti. | `Search_WithInvalidQuery_Returns400WithoutInternalDetails`, `LaboratoryFilterHttpTests` |
| Svi zapisi | „džoker” upit (`%`, `*`, `' OR '1'='1`) vrati sve | upit je običan podniz, nije SQL ni šablon | `Search_WithWildcardOrInjectionLikeText_TreatsItAsPlainText`, `Search_WithInjectionLikeQuery_...` |
| Prikaz u browseru (XSS) | naslov `<img onerror=...>` izvrši skriptu | JSON odgovor; React prikazuje naslov kao tekst, bez `dangerouslySetInnerHTML` | `Search_HtmlInTitle_IsReturnedAsJsonData`, `LabSearch.test.tsx` „HTML u nazivu se prikazuje kao tekst” |
| Interni detalji servera | greška skladišta otkrije connection string ili stack trace | Rezultat `Unavailable` i HTTP granica: generički 500 + `traceId` | `Search_WhenStorageFails_Returns500WithoutInternalDetails` |
| Resursi servera | ogroman odgovor za širok upit | najviše 50 rezultata, `truncated` | `Search_ReturnsAtMostMaxResultsAndMarksTruncated` |
| Rezultati prethodnog korisnika | posle promene korisnika na ekranu ostanu tuđi rezultati | `LabSearch` briše rezultate pri promeni korisnika i posle odbijanja | `LabSearch.test.tsx` „promena korisnika briše rezultate”, „posle odbijanja (401)…” |
| Identitet autora | rezultati pretrage otkriju interni ID drugog korisnika | stavka pretrage (`LaboratorySearchItem`) nema `createdBy` | `Search_ResultsDoNotExposeAuthorId` |
| Rezultati na deljenom računaru | browser ili proxy sačuva rezultate i pokaže ih sledećem korisniku | `Cache-Control: no-store` na svakom odgovoru pretrage (i 200 i 400) | `Search_ResponseIsNeverCached` |
| Nacrti pred tehničkim ulogama | asistent ili administrator pretragom vidi tuđi nacrt | ista politika `laboratory.read`: samo nastavnik-autor čita nacrt | `Search_WhenAssistantOrAdministratorSearches_DoesNotSeeDrafts` (HTTP i servis) |
| Oduzeto pravo | posle oduzimanja prava laboratorija i dalje stiže u rezultatima | provera prava u svakom zahtevu, bez keširanja odluke | `Search_RechecksAccessOnEveryRequest` |
| Broj skrivenih laboratorija | `truncated` ili broj rezultata otkrije da postoje tuđe laboratorije sa istim nazivom | limit i `truncated` se računaju tek posle filtriranja po pravima | `Search_HiddenLaboratoriesDoNotAffectLimitOrTruncation` |
| Delimični rezultati | greška pri proveri prava za jednu laboratoriju vrati ostale bez provere | greška prekida celu pretragu; klijent dobija generički 500 bez rezultata | `Search_WhenAccessCheckFails_ReturnsNoPartialResults`, `Search_WhenAccessCheckFails_Returns500WithoutResults` |

## Bezbednosni zahtevi

- **Provere na serveru:** ruta ima `RequireLabAccess(laboratory.search)` (401/403 pre servisa). Servis ponovo proverava identitet i za svaku laboratoriju traži `laboratory.read` od `IAccessDecision` sa ID-em te laboratorije. Frontend ne filtrira po pravima; on samo prikazuje ono što server vrati (specifikacija, pogl. 1: „Klijentski interfejs nije bezbednosna granica”).
- **Validacija ulaza:** `q` se može pojaviti najviše jednom i može biti prazan. Neprazan tekst ima do 200 znakova posle `Trim()` i ne sme sadržati kontrolne znakove. Pravila za `difficulty`, `type` i ponovljeni `tag` opisana su u [ugovoru o filterima](LAB-05-filtering.md#http-ugovor). Neispravan unos daje `400 INVALID_QUERY` bez teksta upita.
- **Osetljivi podaci:** odgovor ne sadrži tuđe laboratorije ni broj tuđih pogodaka. Stavka rezultata nema interni ID autora. Odgovor se ne kešira (`Cache-Control: no-store`). Log beleži pozivaoca, dužinu upita i broj rezultata, ali ne i sam upit (proizvoljan korisnički tekst).
- **Odbijanje u slučaju greške:** ako provera prava za bilo koju laboratoriju ne uspe, pretraga se prekida i ne vraća delimične rezultate; klijent dobija generički 500 sa `traceId`.
- **Poznata ograničenja:**
  - Pretraga koristi postojeću politiku otvaranja i izvor članstva. Trenutni razvojni `FakeAccessDecision` dopušta `laboratory.read` samo nastavniku; LAB-05 ne proširuje dozvole drugih uloga. Laboratorije učitane bez kursa ostaju skrivene.
  - `X-Test-User` je simulacija identiteta (isto ograničenje kao LAB-01).
  - Pretraga čita sve laboratorije kroz `ListAsync` i filtrira u memoriji. Za veliki broj laboratorija upit treba spustiti u skladište (npr. normalizovana kolona i indeks), uz dogovor sa timom za skladište.
  - Ograničenje broja zahteva (SEC-04) za pretragu nije dodato: postojeći rate limiter pripada Identity modulu (IDN-05), pa je politiku za pretragu potrebno dogovoriti sa tim timom.

## Dokaz rada

- **Fajlovi (backend):**
  - `backend/Platform.Api/Modules/Laboratories/Application/LaboratorySearchService.cs` (pretraga, redosled, limit i rezultat operacije)
  - `backend/Platform.Api/Modules/Laboratories/Application/LaboratorySearchAccess.cs` i `LaboratoryReadAccess.cs` (radnje, članstvo i objavljenost)
  - `backend/Platform.Api/Modules/Laboratories/Application/LaboratorySearchOptionsService.cs` i `LabSearchFilterCatalog.cs` (opcije i definicije filtera)
  - `backend/Platform.Api/Modules/Laboratories/Application/LabTitleSearch.cs` (validacija upita i normalizacija)
  - `backend/Platform.Api/Modules/Laboratories/Application/LaboratoryVisibility.cs` (zajedničko pravilo vidljivosti; `LaboratoryService` ga sada koristi umesto privatne metode, bez promene ponašanja)
  - `backend/Platform.Api/Modules/Laboratories/Application/LabActions.cs` (`laboratory.search`)
  - `backend/Platform.Api/Modules/Laboratories/Infrastructure/FakeAccessDecision.cs` (politika za `laboratory.search`)
  - `backend/Platform.Api/Modules/Laboratories/Api/LaboratorySearchEndpoints.cs` (rute `GET /search` i `GET /search/filters`, mapiranje rezultata), `LaboratoryContracts.cs` (`LaboratorySearchResponse`, `INVALID_QUERY`)
  - `backend/Platform.Api/Modules/Laboratories/LaboratoriesModule.cs` (registracija servisa)
- **Fajlovi (frontend):** `frontend/src/api/labs.ts` (`searchLabs`), `frontend/src/components/labs/LabSearch.tsx`, `labSearch.css`, `LabsSection.tsx` (novi panel).
- **Testovi:**
  - `backend/Laboratories.Tests/LabTitleSearchTests.cs`, `LaboratorySearchServiceTests.cs`, `LaboratorySearchHttpTests.cs`
  - `frontend/src/components/labs/labSearchApi.test.ts`, `LabSearch.test.tsx`
- **Pokretanje testova** (iz korena repozitorijuma):

```powershell
dotnet test backend/Laboratories.Tests/Laboratories.Tests.csproj --configuration Release
dotnet test backend/SecurityLab.slnx --configuration Release
cd frontend; npm ci; npm run build; npm test
```

- **Istorijska ručna demonstracija** (5. novembar 2026, pre uvođenja opcionog `q` i provere sačuvanog kursa):

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet run --project backend/Platform.Api/Platform.Api.csproj --no-launch-profile --urls http://localhost:5080

# drugi terminal: dve laboratorije nastavnika marko, jedna nastavnice jelena
curl.exe -s -X POST http://localhost:5080/api/laboratories -H "X-Test-User: marko:Teacher" -H "Content-Type: application/json" -d '{\"title\":\"RBAC i kontrola pristupa\"}'
curl.exe -s -X POST http://localhost:5080/api/laboratories -H "X-Test-User: marko:Teacher" -H "Content-Type: application/json" -d '{\"title\":\"Analiza logova\"}'
curl.exe -s -X POST http://localhost:5080/api/laboratories -H "X-Test-User: jelena:Teacher" -H "Content-Type: application/json" -d '{\"title\":\"RBAC - Jelenin nacrt\"}'

# 1) marko trazi deo naziva -> 200, samo "RBAC i kontrola pristupa"
curl.exe -i "http://localhost:5080/api/laboratories/search?q=rbac" -H "X-Test-User: marko:Teacher"
# 2) jelena isti upit -> 200, samo njen nacrt (Markov se ne vidi)
curl.exe -i "http://localhost:5080/api/laboratories/search?q=rbac" -H "X-Test-User: jelena:Teacher"
# 3) student -> 200, prazna lista (nacrti nisu za studente)
curl.exe -i "http://localhost:5080/api/laboratories/search?q=rbac" -H "X-Test-User: ana:Student"
# 4) bez identiteta -> 401; prazan upit -> 400 INVALID_QUERY
curl.exe -i "http://localhost:5080/api/laboratories/search?q=rbac"
curl.exe -i "http://localhost:5080/api/laboratories/search?q=" -H "X-Test-User: marko:Teacher"
```

### Izvršena lokalna provera

Provera je izvršena 5. novembra 2026. nad lokalnim izmenama, .NET SDK 10.0.301 i Node.js 24.14.1. To su lokalni rezultati, ne GitHub CI provera.

- `dotnet build backend/SecurityLab.slnx --configuration Release`: uspešno, bez upozorenja.
- `dotnet test backend/Laboratories.Tests/...`: 191 test prošao (112 postojećih + 79 novih za LAB-05), nema neuspešnih.
- `npm run build` (TypeScript + Vite) prošao; `npm test`: 69 testova prošlo (13 novih za LAB-05).
- Ručni HTTP smoke test na `http://127.0.0.1:5080` (Development, skladište u memoriji):

| Zahtev | X-Test-User | Dobijeno |
| --- | --- | --- |
| `GET /api/laboratories/search?q=rbac` | `marko:Teacher` | 200, samo Markova „RBAC i kontrola pristupa” |
| `GET /api/laboratories/search?q=rbac` | `jelena:Teacher` | 200, samo Jelenin „RBAC - Jelenin nacrt” |
| `GET /api/laboratories/search?q=rbac` | `ana:Student` | 200, `items: []` |
| `GET /api/laboratories/search?q=rbac` | nema | 401 |
| `GET /api/laboratories/search?q=` | `marko:Teacher` | 400 `INVALID_QUERY` |
| `GET /api/laboratories/search?q=a&q=b` | `marko:Teacher` | 400 `INVALID_QUERY` |
| `GET /api/laboratories/search?q=' OR '1'='1` | `marko:Teacher` | 200, `items: []` |
| `GET /api/laboratories/search?q=sifr` i `?q=KLJUC` | `marko:Teacher` | 200, „Šifrovanje i ključevi” |
| `GET /api/labs/search?q=analiza` | `marko:Teacher` | 200, „Analiza logova” (alias) |

- Frontend je proveren u browseru (`npm run dev`): nastavnik pronalazi svoju laboratoriju, a posle prelaska na studenta rezultati nestaju i pretraga vraća poruku da nema dostupnih laboratorija.

### Bezbedan pristup rezultatima pretrage

- **Fajlovi:** `backend/Platform.Api/Modules/Laboratories/Api/LaboratoryContracts.cs` (`LaboratorySearchItem` bez `createdBy`), `LaboratoriesEndpoints.cs` (`ToSearchItem`, `Cache-Control: no-store`).
- **Novi testovi (11):**
  - `LaboratorySearchServiceTests`: `Search_WhenAssistantOrAdministratorSearches_DoesNotSeeDrafts` (2), `Search_RechecksAccessOnEveryRequest`, `Search_HiddenLaboratoriesDoNotAffectLimitOrTruncation`, `Search_WhenAccessCheckFails_ReturnsNoPartialResults`
  - `LaboratorySearchHttpTests`: `Search_ResultsDoNotExposeAuthorId`, `Search_ResponseIsNeverCached` (2), `Search_WhenAssistantOrAdministratorSearches_DoesNotSeeDrafts` (2), `Search_WhenAccessCheckFails_Returns500WithoutResults`
- **Provera 6. novembra 2026** (grana spojena sa `main`, lokalno):
  - `Laboratories.Tests`: 210 od 211 prolazi; svih 90 LAB-05 testova prolazi. Jedini pad je `ReviewAuthorizationTests.Approve_WithoutRegisteredPolicy_DeniesBeforeDatabase` (REV-05), koji pada i na čistom `main`.
  - Frontend: `npm run build` i `npm test` 73/73.
- **Šta ova priča ne može dok ne postoji LAB-03:** prava po kursu i članstvu (npr. student vidi objavljene laboratorije svog kursa). LAB-01 laboratorija još nema kurs ni stanje „objavljena”; kad ih dobije, menja se samo `LaboratoryVisibility`, a pretraga i ovi testovi ostaju isti.

## Minimalna dorada bezbednog pristupa (7. novembar 2026)

- `LaboratorySearchService` proverava `laboratory.search` i pri direktnom pozivu servisa, pre validacije upita i čitanja skladišta. Isto važi za opcije filtera. Odbijanje vraća prazan rezultat: `Unauthenticated` (HTTP 401) ili `Forbidden` (HTTP 403).
- Usklađen je `GetFilterOptionsAsync` sa postojećim API ugovorom. Oznake se čitaju samo iz laboratorija koje prođu postojeće pravilo vidljivosti i `laboratory.read`; skriveni metapodaci ne ulaze u opcije.
- `LaboratorySearchAuthorizationTests` dodaje 12 slučajeva za odbijanje pretrage uz dozvoljeno čitanje, oduzimanje prava pri narednom pozivu i odbijanje u servisu nakon početne HTTP provere, na obe putanje pretrage i opcija.
- Provera ove dorade: Release build API-ja i `Laboratories.Tests` prolazi bez upozorenja i grešaka; svih **127 odabranih LAB-05 testova prolazi** (uključujući 12 novih). Testovi su izvršeni direktnim NUnit runnerom u ignorisanom `obj/lab05-security-check` direktorijumu, sa izborom samo `LaboratorySearch*Tests`, `LaboratoryFilter*Tests` i `LabTitleSearchTests`. Izvorni test projekat i njegove zavisnosti nisu menjani radi pokretanja.
- Obim: servis pretrage, dva LAB-05 HTTP handlera, LAB-05 testovi i ovaj dokument. Registracije identiteta, politike pristupa, model laboratorije i skladišta drugih komponenti nisu menjani. Postojeće ograničenje razvojnog identiteta i pravila „samo autor” ostaje; ova dorada ne predstavlja integraciju sa stvarnom sesijom, kursom ili članstvom.

## Provera članstva u pretrazi

Provera članstva u LAB-05 koristi postojeće `ICourseMembership` i `LabOpenPolicy` bez izmene njihovih pravila ili implementacija. Dodati su testovi dozvoljenog i odbijenog pristupa, članstva na drugom kursu, oduzimanja članstva uz naziv/filtere/reset, skrivenih oznaka, zapisa bez kursa i greške izvora članstva. HTTP provera na obe putanje potvrđuje da nakon oduzimanja članstva pretraga i opcije ne izlažu podatke, a otvaranje vraća 404.

Provera: Release build API-ja i test projekta prolazi; svih **134 odabrana LAB-05 testa prolazi**, uključujući 7 novih slučajeva za članstvo. Izvršavanje je obavljeno istim direktnim NUnit runnerom u ignorisanom `obj/lab05-security-check` direktorijumu. Ostali moduli i njihove politike nisu menjani.

## Sledeći koraci

- Kombinovanje i uklanjanje postojećih filtera proširuje isti endpoint i servis; detalji su u [LAB-05-filtering.md](LAB-05-filtering.md). Novi kriterijumi i definisanje osobina nisu deo ovog proširenja.
- Provera sa stvarnom REV objavom kada se poveže sa `ILabPublicContentReader`.
- Dogovor sa timom za skladište oko pretrage u bazi i sa Identity timom oko rate limit politike za pretragu (SEC-04).
