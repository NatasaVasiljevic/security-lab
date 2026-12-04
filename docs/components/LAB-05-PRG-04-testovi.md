# Testovi za LAB-05 i PRG-04

Popis testnih slučajeva u oba projektna paketa. NOVO označava testove dodate na grani `feat/lab-05-prg-04-tests`.

## LAB-05 — backend

### Pretraga po nazivu

Fajlovi `LabTitleSearchTests.cs`, `LaboratorySearchServiceTests.cs`, `LaboratorySearchHttpTests.cs`.

- Validacija praznog, kontrolnim znakom ispunjenog i predugačkog upita. Maksimalni upit posle trimovanja prihvata se.
- Normalizacija slova, dijakritika i razmaka.
- Pretraga po celom ili delu naziva, rezultat bez pogodaka i redosled po početnom poklapanju pa abecedi.
- Limit rezultata, skraćivanje i uticaj skrivenih laboratorija na limit.
- Privatnost nacrta, nevažeći ili anoniman identitet, uloga pozivaoca i dozvola po laboratoriji.
- Ponovna provera dozvole na narednom zahtevu. Greška pristupa ne vraća parcijalne rezultate.
- Student sa članstvom vidi objavljenu laboratoriju sa javnim naslovom. Rezultat pretrage dostupan je istom pozivaocu pri otvaranju.
- Alias rute, rukovanje specijalnim tekstom/HTML-om, izostavljanje ID-ja autora, zabrana keširanja i bezbedne greške.
- **NOVO** `Search_FindsMaximumLengthTitleWithOuterSpaces` — HTTP prihvata upit maksimalnih 200 znakova sa spoljnim razmacima. Postojeći slučaj odbija predugačak upit.

### Filteri i dozvole

Fajlovi `LaboratoryFilterHttpTests.cs`, `LaboratoryFilterServiceTests.cs`, `LaboratorySearchAuthorizationTests.cs`.

- Kombinovanje, uklanjanje i reset filtera, sa ili bez naslova.
- **NOVO** `Search_IntersectsTitleWithMetadataFilters` — naziv, težina, tip i tag moraju odgovarati na obe rute.
- Nevažeće/nepoznate/ponovljene vrednosti, prazan tag, kontrolni znakovi i nepoznat query parametar. Odbijanje pre čitanja metapodataka.
- Tačno poklapanje svih tagova, trimovanje, neosetljivost na velika slova, pretraga pre limita.
- Opcije filtera zahtevaju identitet i prikazuju metapodatke samo za vidljive laboratorije.
- Članstvo se proverava prema sačuvanom kursu. Student vidi objavljeni naslov i tagove, ne nacrt ili laboratoriju iz drugog kursa.
- **NOVO** `SearchAndOptions_ExcludeUnusablePublication` — student ne dobija arhiviranu laboratoriju, objavu sa ID-jem drugog kursa niti njihove tagove. Skrivene metapodatke sistem ne čita.
- Opozvano članstvo ili dozvola pretrage uklanja rezultate i opcije. Greška članstva/metapodataka/skladišta ne vraća delimične rezultate.
- Anoniman pozivalac, laboratorija bez kursa i kompatibilnost postojećih tagova.

## LAB-05 — frontend

Fajlovi `LabSearch.test.tsx`, `LabSearchDemo.test.tsx`, `labSearchApi.test.ts`.

- Prikaz pogodaka, objavljenog statusa, praznog rezultata/upita, skraćenja i naslova kao teksta; oznake pristupačnosti.
- Kombinovanje, uklanjanje i reset filtera; uklanjanje zastarelih rezultata.
- Promena korisnika čisti rezultate/tagove i ignoriše zakašnjeli rezultat pretrage.
- **NOVO** `keeps the current user’s filter options when the previous request finishes last` — zastareli odgovor ne prikazuje tagove prethodnog korisnika.
- Nedostupni metapodaci, ponovno učitavanje filtera i ponašanje demo birača korisnika.
- API adapter: GET, kodiranje query/tagova, `INVALID_QUERY`, autentifikacija, neispravan payload, bezbedne poruke i keširanje.

## PRG-04 — backend HTTP i dozvole

Fajl `CompetencyEndpointsTests.cs`.

- Ulazna autorizaciona politika, validna aktivna sesija, podrazumevano odbijanje i odbijanje pre skladišta.
- Opozvana sesija, blokiran nalog, anoniman korisnik i razvojna zaglavlja bez sesije.
- Nastavnik čita katalog/veze i menja veze. Student čita dozvoljene veze bez prava izmene.
- Idempotentni upis/brisanje, više zasebnih veza, `canManage` po odgovoru servera i nova provera članstva pri sledećem zahtevu.
- Vidljivost prema kursu, objavi i ulozi; tuđ ID ne otkriva laboratoriju ni veze. Vlasništvo laboratorije samo po sebi ne daje pravo izmene.
- Odbijanje nepoznate kompetencije i praznog ID-ja bez mutacije.
- **NOVO** `ActiveStudent_CanReadCompetencyCatalog` — aktivni student čita PRG-04 katalog.
- **NOVO** `EmptyLaboratoryId_ReturnsValidationErrorWithoutMutation` — prazan ID laboratorije vraća 400 za PUT/DELETE bez izmene veza.
- **NOVO** `MissingStore_OnlyReturnsUnavailableForAccessibleLaboratory` — dostupna laboratorija vraća 503, nedostupna/nepostojeća 404 za GET/PUT/DELETE.

## PRG-04 — backend PostgreSQL, model i domen

Fajlovi `CompetencyPersistenceTests.cs`, `CompetencyModelTests.cs`, `CompetencyTests.cs`.

- Početni katalog i migracije; PRG-04 tabele; model i registracija eksplicitnog skladišta.
- Trajnost veza nakon rekreiranja servisa; idempotentni i konkurentni duplikati; uklanjanje jedne veze uz čuvanje drugih.
- Odbijanje nepoznate kompetencije, praznog laboratorijskog ID-ja i brisanja povezane stavke kataloga.
- Stabilni ID-jevi i nazivi, validacija kompetencije i identitet veze.
- **NOVO** `MappingWorkflow_PreservesAuthorizedLinksInPostgres` — HTTP nastavnički upis, studentsko čitanje, odbijena studentska izmena i stanje veza provereni nad izolovanim PostgreSQL-om.

## PRG-04 — frontend

Fajlovi `LaboratoryCompetencies.test.tsx`, `competencies.test.ts`.

- Prikaz read-only i edit kontrola prema `canManage`; dodavanje/brisanje i osvežavanje serverskog stanja.
- Prazan katalog, greška učitavanja, istek sesije i ponovni pokušaj.
- **NOVO** `removes edit controls when the refreshed links become read-only after a save` — sakriva kontrole posle osvežavanja bez dozvole i zadržava potvrđenu vezu.
- API ugovor za katalog/veze, autentifikovanu sesiju, DELETE/204, neotkrivanje zabranjene laboratorije, neispravan JSON, mrežnu grešku i otkazivanje zahteva.

## Rezultati poslednjih ciljanih provera

- LAB-05 backend: **8 prošlo, 0 palo, 0 preskočeno**.
- PRG-04 backend: **12 prošlo, 0 palo, 0 preskočeno**, uključujući izolovani PostgreSQL test.
- UI: **4 ciljana testa prošla**; 30 ostalih testova nije izabrano Vitest filterom.
- TRX: `TestResults/lab05-prg04-1796367751616/`. Ovo nisu puna pokretanja svih testova navedenih ovde.

## Komande za punu temu

LAB-05 backend iz korena repozitorijuma:

```powershell
dotnet test backend/Laboratories.Tests/Laboratories.Tests.csproj -c Release --filter 'FullyQualifiedName~LabTitleSearchTests|FullyQualifiedName~LaboratorySearchHttpTests|FullyQualifiedName~LaboratorySearchServiceTests|FullyQualifiedName~LaboratorySearchAuthorizationTests|FullyQualifiedName~LaboratoryFilterHttpTests|FullyQualifiedName~LaboratoryFilterServiceTests'
```

LAB-05 frontend iz `frontend`:

```powershell
npm.cmd test -- --maxWorkers=2 src/components/labs/LabSearch.test.tsx src/components/labs/LabSearchDemo.test.tsx src/components/labs/labSearchApi.test.ts
```

PRG-04 backend sa PostgreSQL:

```powershell
pwsh -File scripts/test-competencies-postgres.ps1
```

PRG-04 frontend iz `frontend`:

```powershell
npm.cmd test -- --maxWorkers=2 src/components/competencies/LaboratoryCompetencies.test.tsx src/api/competencies.test.ts
```
