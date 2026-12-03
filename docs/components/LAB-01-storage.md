# Komponenta projekta: LAB-01 skladiste laboratorija i revizije

**Tim:** 14

**Student:** Gordana Petrovic (PR 51/2023)

**Zahtevi iz specifikacije:** LAB-01 (kreiranje laboratorije sa trajnim ID; kriterijum: ID ostaje isti kroz revizije i izmene naslova)

**Grane:** `feature/LAB-01-storage` (KT1), `feature/LAB-01-storage-result` (Result pattern), `feature/LAB-01-kt2-contract-tests` (KT2)

## Odgovornosti i granice

- **Procesi i scenariji:**
  - Cuvanje laboratorije pod njenim trajnim ID-em i citanje po ID-u. Cuvaju se ID, kurs, naslov, status, autor i UTC vreme kreiranja; pri ucitavanju se laboratorija rekonstruise kroz `Laboratory.Rehydrate`, bez novog ID-a.
  - Izmena vazi tek kada se sacuva (`UpdateAsync`), kao red u bazi. Kurs, autor i vreme kreiranja se izmenom ne menjaju.
  - Dodavanje revizije laboratoriji: skladiste dodeljuje sledeci broj (1, 2, 3...), a ID laboratorije ostaje isti.
  - Odbijanje revizije za nepostojecu laboratoriju i odbijanje druge laboratorije sa vec postojecim ID-em.
- **Ugovori sa drugim delovima:**
  - `ILaboratoryRepository` (`Application`) je jedini ulaz u skladiste. LAB-01 API ga koristi posle serverske provere prava.
  - Skladiste ne proverava prava: provera ostaje u filteru / aplikacionom servisu, pre poziva skladista.
  - Postoje dve implementacije istog ugovora: `InMemoryLaboratoryRepository` (memorija, testovi i razvoj) i `PostgresLaboratoryRepository` (PostgreSQL adapter Tima 20 nad `Platform.LaboratoryPersistence`).
- **Stanje implementacije:**
  - Implementirano i pokriveno testovima: `LabRevision`, `ILaboratoryRepository`, `RepositoryResult`, `InMemoryLaboratoryRepository`.
  - KT2: isti testovi ugovora prolaze nad memorijom i nad PostgreSQL-om (vidi "Testovi ugovora").

## Greske bez izuzetaka (Result pattern)

Skladiste ne baca izuzetke. Svaka operacija koja moze da ne uspe vraca rezultat sa statusom, a pozivalac (npr. `LaboratoryService`) odlucuje sta to znaci za HTTP odgovor.

| Operacija | Vraca | Moguci statusi |
| --- | --- | --- |
| `AddAsync` | `RepositoryResult` | `Ok`, `DuplicateId`, `InvalidInput`, `Unavailable` |
| `UpdateAsync` | `RepositoryResult` | `Ok`, `NotFound`, `InvalidInput`, `Unavailable` |
| `AddRevisionAsync` | `RepositoryResult<LabRevision>` | `Ok` (sa revizijom), `NotFound`, `Unavailable` |
| `GetRevisionsAsync` | `RepositoryResult<IReadOnlyList<LabRevision>>` | `Ok` (sa listom), `NotFound`, `Unavailable` |
| `GetByIdAsync` | `Laboratory?` | `null` ako ne postoji |
| `ListAsync` | `IReadOnlyList<Laboratory>` | uvek lista |

Ako skladiste nije podeseno (nema baze van Development okruzenja), koristi se `UnavailableLaboratoryRepository` (Tim 20): upis i revizije vracaju status `Unavailable`, citanje ne nalazi nista (`null` / prazna lista). Nista se ne cita ni ne upisuje i nema izuzetaka.

`LabRevision.Create(...)` takodje ne baca izuzetak, nego vraca `LabRevisionResult` sa razlogom odbijanja (`EmptyId`, `EmptyLaboratoryId`, `NumberBelowOne`).

**SOLID:** tipovi rezultata su u posebnim fajlovima (S); nova greska se dodaje novom vrednoscu enum-a (O); obe implementacije vracaju iste statuse za iste situacije, sto dokazuju testovi ugovora (L); interfejs ima samo sest metoda (I); servis zavisi od `ILaboratoryRepository`, ne od konkretne klase (D).

## Arhitektura komponente

```mermaid
flowchart LR
  API["LAB-01 API / LaboratoryService"] -->|"posle provere prava"| REPO[["ILaboratoryRepository"]]
  REPO --> MEM["InMemoryLaboratoryRepository"]
  REPO --> PG["PostgresLaboratoryRepository (Tim 20)"]
  PG --> STORE["PostgresLaboratoryStore / LaboratoryDbContext"]
  STORE --> DB[("PostgreSQL, sema authoring")]
  MEM --> DOM["Domain: Laboratory, LabRevision"]
  PG --> DOM
  CONTRACT["Testovi ugovora (KT2)"] --> MEM
  CONTRACT --> PG
```

### Model podataka

```mermaid
erDiagram
  LABORATORY ||--o{ LAB_REVISION : "ima"
  LABORATORY {
    Guid Id "trajni, dodeljuje server"
    Guid CourseId "kurs, ne menja se"
    string Title "1-200 znakova"
    LabStatus Status "Draft ili Archived"
    Guid CreatedBy "autor"
    DateTimeOffset CreatedAt "UTC"
  }
  LAB_REVISION {
    Guid Id "dodeljuje server"
    Guid LaboratoryId "uvek postojeca laboratorija"
    int Number "1, 2, 3... po laboratoriji"
  }
```

`Laboratory 1 — 0..* LabRevision`. Nova laboratorija nema revizija. Broj revizije se racuna posebno za svaku laboratoriju. U PostgreSQL-u su to tabele `authoring.laboratories` i `authoring.lab_revisions` (migracije Tima 20 u `Platform.LaboratoryPersistence`).

## Odnos prema REV modulu (Tim 4)

REV (`ReviewService`) pri objavi revizije sam dodeljuje broj po `LaboratoryId` (tabela `ReviewOperations`). LAB-01 ima svoj brojac u `authoring.lab_revisions`. Brojaci su potpuno odvojeni i ne citaju jedan drugog.

**Odluka:** zvanicni broj revizije (za objavu i prikaz) daje REV. LAB-01 brojac je interni i sluzi kao dokaz kriterijuma LAB-01 da ID laboratorije ostaje isti kroz revizije. Oba se vezuju za isti trajni `LaboratoryId`, pa odluka ne trazi izmenu koda ni u jednom modulu. Odluka je poslata Timu 4 na uvid.

## Dijagram toka podataka (DFD)

```mermaid
flowchart LR
  T["Nastavnik / student (nepouzdana zona)"] -->|"HTTP zahtev"| F
  subgraph SERVER["Server: granica poverenja"]
    F["1. Provera identiteta i prava"] -->|"dozvoljeno"| S["2. Upis / citanje (ILaboratoryRepository)"]
    F -->|"401 / 403"| X["Odbijeno, skladiste se ne poziva"]
    S -->|"nova laboratorija, izmena"| D1[("Laboratorije")]
    S -->|"nova revizija: sledeci broj"| D2[("Revizije")]
    D1 -->|"laboratorija po ID-u"| S
    D2 -->|"revizije po broju"| S
    S -->|"NotFound / DuplicateId / InvalidInput"| E["Status greske, nista se ne upisuje"]
  end
  S -->|"rezultat"| T
  X --> T
  E --> T
```

**Ko sme da pise:** upis (nova laboratorija, izmena, revizija) dozvoljen je samo posle serverske provere prava. Klijent nikad ne bira ID laboratorije ni broj revizije: oba dodeljuje server.

## Bezbednosni zahtevi

- **Provere na serveru:** skladiste se poziva tek posle provere prava; odbijen zahtev ne dolazi do podataka.
- **Integritet identiteta:** postojeca laboratorija se ne moze pregaziti novom sa istim ID-em (status `DuplicateId`; u PostgreSQL-u to cuva i primarni kljuc); ID se ne menja izmenom ni revizijama.
- **Integritet revizija:** broj dodeljuje skladiste (u memoriji pod zakljucavanjem, u bazi u serijalizovanoj transakciji), pa istovremeni zahtevi ne dobijaju isti broj; revizija nepostojece laboratorije se odbija (`NotFound`) i nista se ne upisuje.
- **Ulaz:** `null` se odbija (`InvalidInput`); prazni ID-evi i broj manji od 1 se odbijaju u `LabRevision.Create`.
- **Rekonstrukcija:** skladiste ne vraca sacuvani objekat nego novu instancu kroz `Rehydrate`, pa nesacuvana izmena ne zavrsava u skladistu.
- **Osetljivi podaci:** skladiste ne cuva lozinke ni tokene; kredencijali baze su samo u lokalnom `.env` / konfiguraciji, nikad u Gitu. Testna baza ima nasumicnu lozinku i postoji samo dok traju testovi.

## Testovi ugovora (KT2)

Jedan skup testova (`LaboratoryRepositoryContract`) zna samo za `ILaboratoryRepository`. Pokrece se dva puta:

- `InMemoryLaboratoryRepositoryContractTests` nad memorijom,
- `PostgresLaboratoryRepositoryContractTests` nad pravim PostgreSQL 17 (privremeni kontejner preko Testcontainers, migracije `LaboratoryDbContext`). Svako citanje posle upisa ide kroz novi `DbContext`, pa se proverava sta je zaista u bazi.

Ako obe implementacije prodju iste testove, ponasaju se isto i mogu se zameniti bez izmena u ostatku sistema.

| Test ugovora | Sta dokazuje |
| --- | --- |
| `RevisionsAndRename_KeepTheSameLaboratoryId` | kriterijum LAB-01: ID isti kroz revizije i promenu naslova |
| `Add_ThenReadAgain_ReturnsSameLaboratory` | svi podaci se cuvaju i citaju isto |
| `Rename_KeepsIdAndChangesOnlyTitle` | izmena menja samo naslov; kurs, autor i vreme ostaju |
| `AddRevision_NumbersFromOneAndPointsToSameLaboratory` | revizije 1, 2, 3 za istu laboratoriju |
| `GetRevisions_ReturnsOnlyRevisionsOfThatLaboratory` | brojevi se racunaju po laboratoriji |
| `GetRevisions_ForNewLaboratory_ReturnsEmptyList` | nova laboratorija nema revizija |
| `List_ContainsAddedLaboratories` | lista sadrzi sacuvane laboratorije |
| `Add_WithExistingId_ReturnsDuplicateIdAndKeepsOriginal` | dupli ID se odbija, original ostaje |
| `Update_ForMissingLaboratory_ReturnsNotFoundAndDoesNotCreateIt` | izmena nepostojece ne pravi novu |
| `AddRevision_ForMissingLaboratory_ReturnsNotFound` | revizija nepostojece laboratorije se odbija |
| `GetRevisions_ForMissingLaboratory_ReturnsNotFound` | isto za citanje revizija |
| `GetById_ForMissingLaboratory_ReturnsNull` | nepostojeca laboratorija nije nadjena |
| `Add_WithNull_ReturnsInvalidInput`, `Update_WithNull_ReturnsInvalidInput` | neispravan ulaz se odbija |

## Poznata ogranicenja

- **Poznato ogranicenje (istovremene revizije u PostgreSQL-u):** provereno je da 10 istovremenih zahteva za reviziju iste laboratorije ne moze da dobije dupli broj, jer `PostgresLaboratoryStore` (Tim 20) broj dodeljuje u serijalizovanoj transakciji uz jedinstveni indeks `(laboratory_id, number)`. Zahtev koji izgubi trku medjutim ne dobija rezultat, nego PostgreSQL gresku serijalizacije (`40001`) koja se propusta kao izuzetak, bez ponovnog pokusaja. Integritet je sacuvan, ali takav zahtev ne uspeva. Ispravka (ponovni pokusaj ili `RepositoryResult` za konflikt) pripada vlasniku adaptera (Tim 20) i prijavljena im je; LAB-01 kod se ne menja. Test istovremenih revizija za PostgreSQL bice dodat u ugovor kada ispravka bude u `main`-u. U memoriji isti scenario pokriva `ConcurrentRevisions_GetUniqueConsecutiveNumbers` (`Laboratories.Tests`).

## Dokaz rada

- **Fajlovi:**
  - `backend/Platform.Api/Modules/Laboratories/Domain/LabRevision.cs`, `LabRevisionResult.cs`
  - `backend/Platform.Api/Modules/Laboratories/Application/ILaboratoryRepository.cs`, `RepositoryResult.cs`
  - `backend/Platform.Api/Modules/Laboratories/Infrastructure/InMemoryLaboratoryRepository.cs`
  - `backend/Laboratories.Tests/LaboratoryRepositoryTests.cs`, `LabRevisionTests.cs`
  - `backend/Platform.Laboratories.IntegrationTests/Lab01Storage/` (testovi ugovora, KT2)
- **Pokretanje** (iz korena repozitorijuma, .NET SDK 10):

```powershell
# Jedinicni testovi skladista (bez baze)
dotnet test backend/Laboratories.Tests/Laboratories.Tests.csproj

# Testovi ugovora nad memorijom i PostgreSQL-om (potreban pokrenut Docker Desktop)
dotnet test backend/Platform.Laboratories.IntegrationTests/Platform.Laboratories.IntegrationTests.csproj --filter "Category=LAB-01"
```

Testovi ugovora sami podizu privremenu PostgreSQL bazu u Docker-u i brisu je na kraju, pa nije potreban `docker compose` ni `.env`. Za rucno pokretanje aplikacije sa bazom koristi se `docker compose up -d` iz korena, uz `POSTGRES_USER`, `POSTGRES_DB` i `POSTGRES_PASSWORD` u lokalnom `.env` (port samo na `127.0.0.1:5432`).

- **Rezultati (lokalno, 30. novembar 2026):** `Laboratories.Tests` 388 ukupno, 0 neuspesnih; testovi ugovora 28 (14 memorija + 14 PostgreSQL), 0 neuspesnih. U CI-ju se testovi ugovora izvrsavaju u postojecoj proveri "REV-05 domain and persistence".

- **Kljucni jedinicni testovi:**

| Test | Sta dokazuje |
| --- | --- |
| `AfterTwoRevisions_LaboratoryIdIsUnchanged` | kriterijum LAB-01: ID isti posle 2 revizije |
| `RevisionNumbers_GrowOneTwoThree` | broj revizije raste 1, 2, 3 |
| `AddRevision_ForNonExistingLaboratory_ReturnsNotFound` | revizija nepostojece laboratorije vraca `NotFound` |
| `RenameAndUpdate_KeepsIdAndRevisions` | izmena naslova ne menja ID ni revizije |
| `Add_WithExistingId_ReturnsDuplicateIdAndKeepsOriginal` | postojeca laboratorija se ne pregazuje |
| `ChangeWithoutUpdate_IsNotStored` | izmena vazi tek posle cuvanja |
| `ConcurrentRevisions_GetUniqueConsecutiveNumbers` | istovremene revizije dobijaju jedinstvene brojeve |
