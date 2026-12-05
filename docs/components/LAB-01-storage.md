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

## Pretnje, kontrole, testovi i dokaz

Specifikacija 7.1: tabela pretnja–kontrola–test–dokaz za skladiste laboratorija i revizija.

| Pretnja | Kontrola | Test | Dokaz |
| --- | --- | --- | --- |
| Postojeca laboratorija se pregazi novom sa istim ID-em | u memoriji `TryAdd`, u PostgreSQL-u primarni kljuc; vraca se `DuplicateId`, original ostaje | `Add_WithExistingId_ReturnsDuplicateIdAndKeepsOriginal` (jedinicni i ugovor) | test prolazi nad memorijom i PostgreSQL-om |
| Izmena promeni ID, kurs, autora ili vreme kreiranja | izmena menja samo naslov i status; ID ostaje isti kroz revizije | `RevisionsAndRename_KeepTheSameLaboratoryId`, `Rename_KeepsIdAndChangesOnlyTitle`, `RenameAndUpdate_KeepsIdAndRevisions` | testovi prolaze nad memorijom i PostgreSQL-om |
| Nesacuvana izmena objekta zavrsi u skladistu | cuva se kopija podataka; citanje vraca novu instancu kroz `Laboratory.Rehydrate` | `ChangeWithoutUpdate_IsNotStored` | test prolazi |
| Dve istovremene revizije dobiju isti broj | memorija: zakljucavanje (`lock`); PostgreSQL: Serializable transakcija, jedinstveni indeks i do 20 ponovljenih pokusaja (Tim 20, #459) | `ConcurrentRevisions_GetUniqueConsecutiveNumbers` (50 zahteva, memorija), `ConcurrentRevisions_TenRequests_CreateNumbersOneToTen` (10 zahteva, PostgreSQL, Tim 20) | testovi prolaze; brojevi bez duplikata i rupa |
| Revizija za nepostojecu laboratoriju | `NotFound`, nista se ne upisuje | `AddRevision_ForMissingLaboratory_ReturnsNotFound`, `AddRevision_ForNonExistingLaboratory_ReturnsNotFound` | testovi prolaze |
| Neispravan ulaz (prazno, prazan ID, broj manji od 1) srusi zahtev | `InvalidInput` i `LabRevisionResult` sa razlogom, bez izuzetaka | `Add_WithNull_ReturnsInvalidInput`, `Update_WithNull_ReturnsInvalidInput`, `Create_WithEmptyLaboratoryId_IsRejected`, `Create_WithEmptyRevisionId_IsRejected`, `Create_WithNumberBelowOne_IsRejected` | testovi prolaze |
| Bez baze van Development-a podaci se tiho cuvaju u memoriji i nestanu | `UnavailableLaboratoryRepository` (fail closed): upis vraca `Unavailable`, citanje ne nalazi nista, bez izuzetaka | `UnavailableLaboratoryRepositoryTests` (5 testova) | testovi prolaze |
| Lozinka baze dospe u Git | samo lokalni `.env` (u `.gitignore`); testna baza ima nasumicnu lozinku i postoji samo dok traju testovi | pregled `.gitignore` i `PostgresLaboratoryRepositoryContractTests` | `.env` i `.env.*` su u `.gitignore` |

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


## Istovremeno dodavanje revizija

PostgresLaboratoryStore koristi Serializable transakcije i jedinstveni indeks za broj revizije po laboratoriji.

Kod PostgreSQL konflikata 40001 i odgovarajuceg 23505 ponavlja se cela transakcija, ukljucujuci ponovno citanje poslednjeg broja revizije.

Broj pokusaja je ogranicen na 20. Nakon iscrpljenih pokusaja skladiste vraca Conflict, koji PostgresLaboratoryRepository prevodi u RepositoryResult.Unavailable. Nepostojeca laboratorija i dalje vraca NotFound.

Integracioni test ConcurrentRevisions_TenRequests_CreateNumbersOneToTen proverava da deset istovremenih zahteva uspesno kreira revizije 1-10, bez duplikata i rupa, i proverava zapise u PostgreSQL bazi.

Lokalna provera Tima 20 u #459 (pre dodatnih testova ponovnih pokusaja): LAB-01 testovi 29/29 uspesno. Trenutni rezultat (33/33) je u odeljku "Dokaz rada".


## Dokaz rada

- **Fajlovi:**
  - `backend/Platform.Api/Modules/Laboratories/Domain/LabRevision.cs`, `LabRevisionResult.cs`
  - `backend/Platform.Api/Modules/Laboratories/Application/ILaboratoryRepository.cs`, `RepositoryResult.cs`
  - `backend/Platform.Api/Modules/Laboratories/Infrastructure/InMemoryLaboratoryRepository.cs`
  - `backend/Laboratories.Tests/LaboratoryRepositoryTests.cs`, `LabRevisionTests.cs`, `UnavailableLaboratoryRepositoryTests.cs`
  - `backend/Platform.Laboratories.IntegrationTests/Lab01Storage/` (testovi ugovora, KT2)
- **Pokretanje** (iz korena repozitorijuma, .NET SDK 10):

```powershell
# Jedinicni testovi skladista, revizije i Unavailable (bez baze, bez Docker-a)
dotnet test backend/Laboratories.Tests/Laboratories.Tests.csproj --filter "FullyQualifiedName~LaboratoryRepositoryTests|FullyQualifiedName~UnavailableLaboratoryRepositoryTests|FullyQualifiedName~LabRevisionTests"

# Testovi ugovora nad memorijom i PostgreSQL-om (potreban pokrenut Docker Desktop)
dotnet test backend/Platform.Laboratories.IntegrationTests/Platform.Laboratories.IntegrationTests.csproj --filter "TestCategory=LAB-01"
```

Testovi ugovora sami podizu privremenu PostgreSQL bazu u Docker-u i brisu je na kraju, pa nije potreban `docker compose` ni `.env`. Za rucno pokretanje aplikacije sa bazom koristi se `docker compose up -d` iz korena, uz `POSTGRES_USER`, `POSTGRES_DB` i `POSTGRES_PASSWORD` u lokalnom `.env` (port samo na `127.0.0.1:5432`).

- **Rezultati (lokalno, 5. decembar 2026, posle #459):** jedinicni testovi skladista, revizije i `Unavailable` 27, 0 neuspesnih; LAB-01 testovi u `Platform.Laboratories.IntegrationTests` 33 (14 ugovora nad memorijom + 14 nad PostgreSQL-om + 5 PostgreSQL testova Tima 20 iz #459), 0 neuspesnih. U CI-ju se testovi ugovora izvrsavaju u postojecoj proveri "REV-05 domain and persistence".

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

## Upotreba AI alata

AI asistent mi je pomagao da razumem postojeci kod i ugovore drugih timova (adapter Tima 20, REV), da pripremim testove ugovora i dokumentaciju i da proverim uskladjenost sa `main` granom. Sve izmene sam pregledala, pokrenula testove lokalno i proverila da mogu da objasnim svaki deo koda.
