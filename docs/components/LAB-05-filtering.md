# LAB-05: kombinovanje, uklanjanje i reset filtera

**Zahtev:** Kao korisnik, želim da kombinujem postojeće filtere, uklanjam pojedinačne filtere ili resetujem sve filtere, kako bih lakše suzio ili proširio rezultate pretrage laboratorija.

**Doprinosi:** Milija Jovanović (`@milijajovanovic`) — kombinovanje, uklanjanje i reset filtera i dalja integracija; Zorana Jošić (`@zoranajosic`) — osnovna pretraga po nazivu i bezbedni rezultati. Kanonski PR je [#147](https://github.com/owlCoder/security-lab/pull/147); prethodni [#101](https://github.com/owlCoder/security-lab/pull/101) u celosti je sadržan u njegovoj istoriji.

## Odgovornosti

Proširen je postojeći LAB-05 tok iz [LAB-05-search.md](LAB-05-search.md). LAB-02 definiše i čuva težinu, tip i oznake. LAB-05 koristi postojeće `LaboratoryDifficulty`, `LaboratoryType` i `LaboratoryMetadata` i čita metapodatke preko `ILaboratoryMetadataReader.GetAsync`.

`LabSearchFilterCatalog` na jednom mestu definiše parametar, pravilo podudaranja i izvor ponuđenih vrednosti za svaki filter, po uzoru na katalog politika IDN-05. `LaboratorySearchService` pretražuje i rangira rezultate, a `LaboratorySearchOptionsService` sastavlja opcije. Oba koriste `LaboratorySearchAccess`, koji primenjuje `laboratory.read` i zajedničku proveru `LaboratoryReadAccess`. [Katalog politika IDN-05](identity/IDN-05.md#component-architecture)

Pretraga zavisi od `ILaboratoryListing`, a čitanje metapodataka od `ILaboratoryMetadataReader`. Postojeći `ILaboratoryRepository` i `ILaboratoryMetadataStore` nasleđuju te uže ugovore. DI registracija koristi postojeće adaptere; servisi pretrage ne zahtevaju metode za upis. `LabSearchFilters.Bind` prijavljuje neispravno vezivanje parametara kroz stanje objekta, a enum vrednosti proverava bez bacanja izuzetka.

## Ponašanje korisničkog interfejsa

- Korisnik može da izabere jednu postojeću težinu, jedan postojeći tip i više postojećih oznaka, uz opcioni naziv ili deo naziva laboratorije.
- Svi izabrani kriterijumi se kombinuju logičkim **I**: laboratorija mora da ima izabranu težinu, tip i svaku izabranu oznaku. Neizabrani kriterijum ne ograničava rezultate.
- Aktivni izbori imaju zasebne komande za uklanjanje. Uklanjanje jednog izbora čuva ostale kriterijume i odmah ponavlja pretragu na serveru.
- „Resetuj sve filtere” uklanja težinu, tip i sve oznake, zadržava tekst pretrage i odmah osvežava rezultate. Korisnik može zasebno da obriše naziv i pretraži sve dostupne laboratorije.
- Promena kriterijuma uklanja prethodne rezultate do ponovnog slanja pretrage. Zastareli odgovori ne smeju da prepišu novije rezultate, uključujući reset i promenu korisnika.
- Oznake se biraju iz osobina dostupnih laboratorija; interfejs ne omogućava njihovo kreiranje ili izmenu.

## HTTP ugovor

Kanonske putanje su ispod `/api/laboratories`; isti handleri postoje i preko `/api/labs`.

```http
GET /api/laboratories/search?q=pristup&difficulty=Easy&type=AccessControl&tag=security&tag=access
```

`q`, `difficulty` i `type` mogu da se pojave najviše jednom. `q` je opcion i može biti prazan. Za težinu i tip koriste se nazivi postojećih LAB-02 enum vrednosti, bez razlikovanja velikih i malih slova. Brojčane ili nepoznate enum vrednosti se odbijaju. Parametar `tag` se ponavlja za svaku izabranu oznaku; oznake se porede kao cele vrednosti, nakon uklanjanja rubnih razmaka i bez razlikovanja velikih i malih slova. Kontrolni znakovi, predugačak tekst i nepoznati parametri daju `400 INVALID_QUERY`.

Oblik rezultata je nepromenjen: `{ items, truncated }`, sa najviše 50 rezultata. Laboratorija bez metapodataka može biti u pretrazi bez filtera; kada postoji filter po osobinama, takva laboratorija ne zadovoljava filter.

```http
GET /api/laboratories/search/filters
```

Odgovor sadrži `{ difficulties, types, tags, metadataAvailable }`. Težine i tipovi potiču iz postojećih LAB-02 enum vrednosti, a oznake samo iz metapodataka laboratorija koje pozivalac sme da čita. Opcije ne zavise od trenutno izabrane kombinacije, pa korisnik može da proširi pretragu uklanjanjem izbora.

## DFD: pretraga, opcije i provera pristupa

Kanonski DFD pretrage sa kombinovanim filterima nalazi se u [LAB-05-search.md](LAB-05-search.md#dfd-sa-granicom-poverenja-klijentserver). Ovaj dokument ga ne ponavlja; ispod je prikazan samo dodatni tok za učitavanje opcija filtera. Oba toka prolaze istu serversku proveru pristupa. U narednom dijagramu ulaz i izlaz predstavljaju isti klijent, a oznake P i D označavaju procese i logička skladišta.

### Učitavanje opcija filtera

Težine i tipovi dolaze iz LAB-02 enum vrednosti. Kada skladište nije konfigurisano, odgovor ima prazne oznake i `metadataAvailable: false`, uz preskakanje čitanja laboratorija i metapodataka.

Dijagram ispod zadržava prethodne oznake širih skladišnih ugovora. Aktuelni servisi koriste `ILaboratoryListing` i `ILaboratoryMetadataReader`, kako je opisano u odeljku „Odgovornosti“.

```mermaid
flowchart TB
  C["Klijent pretrage · zahtev"]
  R["Klijent pretrage · odgovor"]

  subgraph SERVER["Serverska granica poverenja · LAB-05"]
    P1(["P1 · Proveri identitet<br/>i laboratory.search"])
    P3(["P3 · Utvrdi vidljivost<br/>laboratory.read i LabOpenPolicy"])
    P7(["P7 · Prikupi dostupne oznake"])
    P6(["P6 · Pripremi opcije filtera<br/>i prijavi dostupnost metapodataka"])
    D1[("D1 · Laboratorije<br/>ILaboratoryRepository")]
    D2[("D2 · LAB-02 metapodaci<br/>ILaboratoryMetadataStore")]

    P1 -->|"Odobren zahtev za opcije"| P6
    P1 -->|"Identitet pozivaoca<br/>kada je D2 konfigurisan"| P3
    D1 -->|"Zapisi laboratorija"| P3
    P3 -->|"ID dostupnih laboratorija"| P7
    P7 -->|"ID za čitanje metapodataka"| D2
    D2 -->|"Oznake dostupnih laboratorija"| P7
    P7 -->|"Jedinstvene sortirane oznake"| P6
  end

  C -->|"GET /search/filters · ulaz identiteta"| P1
  P1 -->|"401 ili 403 · odbijanje"| R
  P6 -->|"200 · difficulties, types, tags,<br/>metadataAvailable"| R

  style SERVER fill:none,stroke:#64748b,stroke-dasharray:6 4
```

I pretraga i učitavanje opcija prolaze postojeću serversku proveru pristupa i vraćaju `Cache-Control: no-store`. Metapodaci skrivenih laboratorija se ne čitaju i njihove oznake ne ulaze u opcije. Filteri se primenjuju pre ograničavanja rezultata i računanja `truncated`. LAB-05 koristi postojeće `ICourseMembership` i `LabOpenPolicy`, kao otvaranje laboratorije, uz `laboratory.read`. Članstvo se čita za sačuvani kurs u svakom zahtevu; laboratorije bez kursa i rezultati posle oduzimanja članstva ostaju skriveni i nakon uklanjanja ili resetovanja filtera. LAB-05 ne menja pravila, upis ili izvor članstva drugih komponenti.

## Dostupnost metapodataka

Postojeći PostgreSQL metadata store se registruje kada je podešen `ConnectionStrings:Authoring`. Ako izvor metapodataka nedostaje, opcije vraćaju `metadataAvailable: false`, interfejs onemogućava filtere po osobinama, a pretraga po nazivu ili bez filtera ostaje dostupna. Direktan zahtev sa filterima tada daje `503 FILTERS_UNAVAILABLE`. Kada čitanje podešenog izvora ne uspe, servis vraća `Unavailable`, a HTTP sloj daje `500` sa `traceId`. Otkazivanje daje `Canceled` bez delimičnih rezultata i mapira se na `499`.

## Provera

### SOLID i obrazac rezultata — evidencija dopunjena 6. decembra 2026.

Poslednje završno pokretanje pre usklađivanja sa `origin/main` na `6430148e` imalo je **170 uspešnih LAB-05 testova**, bez neuspešnih. Prošlo je i **25 testova zajedničkog LAB rutiranja i pristupa**. Zajednički odabrani frontend skup za LAB-05 i PRG-04 imao je **88 uspešnih testova**; taj broj se ne odnosi samo na filtere. To su rezultati prethodne lokalne provere, a ne dokaz pokretanja celog rešenja posle povlačenja novog `main`.

Provereni su neispravan tekst i `null` u `TryFold`, status `Unavailable` pri kvaru zavisnosti, bezbedni HTTP odgovori i `Canceled` bez delimičnih rezultata pri otkazivanju tokom čitanja metapodataka. Testovi koji su očekivali propagiranje izuzetka sada proveravaju status i prazne rezultate. Test adapteri namerno mogu da bace izuzetak da bi proverili ovu granicu.

Ranije datirane provere u nastavku ostaju istorijska evidencija.

Posle povlačenja `origin/main` na `6430148e`, uz sačuvane lokalne SOLID izmene, uspešno su ponovljeni API build (bez upozorenja i grešaka), produkcioni frontend build i svih **88 odabranih frontend testova** iz šest fajlova za LAB-05 i PRG-04. Backend testovi i PostgreSQL testovi u ovom koraku nisu ponovo pokretani. `git diff --check` prolazi, a svih deset Mermaid blokova u pet dokumenata LAB-05/PRG-04 ostalo je neizmenjeno u ovom ažuriranju tekstova.

### Usklađivanje sa aktuelnim `main` i LAB-02 (17. novembar 2026)

- Pri merge-u sa `main` sačuvani su `LabActions.Search` i nova kolekcija `LabActions.All`, koja sada uključuje i `Search`. Obe rute (`/search` i `/search/filters`) i oba prefiksa imaju `RequireAccess(laboratory.search)` uz postojeći `RequireLabAccess` i provere u servisu. LAB-05 rute više nisu izuzeci u ACC-05 inventaru.
- `Program.cs` poziva postojeći `AddLaboratoryPersistence` kada je podešen `ConnectionStrings:Authoring`. On registruje `ILaboratoryMetadataStore` i `ILaboratoryStore` kao isti scoped `PostgresLaboratoryStore`. LAB-05 dobija metadata store kroz konstruktor servisa; ne uvodi zasebnu produkcionu registraciju ni alternativno skladište. Bez ove konfiguracije filteri ostaju nedostupni (`503 FILTERS_UNAVAILABLE`), dok opcije vraćaju `metadataAvailable: false`.
- LAB-02 katalog koristi `GET /api/catalog?search=...&difficulty=...&type=...&tag=...` i vraća niz stavki sa metapodacima. LAB-05 zadržava `q`, ponovljeni `tag` i `{ items, truncated }`. To su dva zasebna HTTP ugovora koja čitaju iste LAB-02 vrednosti; LAB-02 rute, oblik odgovora i autentifikacija nisu menjani.
- `LaboratorySearchCatalogContractTests` proverava produkcionu DI registraciju i HTTP koegzistenciju kataloga i oba LAB-05 aliasa sa zajedničkim podacima i metapodacima. HTTP test koristi pravi `CatalogService`, uz test izvore za skladište, sesiju, članstvo i javni sadržaj; nije dokaz PostgreSQL rada od kraja do kraja.
- Zadržano ograničenje van opsega LAB-05: postojeći `StoredLaboratory`/PostgreSQL adapter još ne prenosi `CourseId` (opisano i u LAB-03). Takva laboratorija ostaje skrivena pri otvaranju i pretrazi. Sama registracija metapodataka zato ne znači da je produkciona pretraga potpuno funkcionalna; potrebno je zasebno usklađivanje LAB-03 sa timom za skladište. LAB-05 ne zaobilazi proveru kursa.
- Lokalna provera: Release build celog rešenja prolazi; 319 postojećih `Laboratories.Tests` testova i sva 3 nova contract testa prolaze, kao i 361 `Platform.Access.Tests` test, frontend build i svih 153 frontend testova. EF provera potvrđuje da nema izmena modela posle poslednje migracije. Smoke test pokrenutog API-ja na oba aliasa potvrđuje kreiranje (201), pretragu (200, očekivani ID, `no-store`), opcije bez metapodataka (200, `metadataAvailable: false`), filter bez izvora (503) i anonimnu pretragu (401).
- Lokalni Docker nije bio pokrenut: puna provera rešenja zato ima infrastrukturne padove i preskočene PostgreSQL testove; nije zabeležena kao uspešna. Build prijavljuje NU1900 upozorenja zbog nedostupnog NuGet izvora za podatke o ranjivostima. Puni PostgreSQL rezultat proverava se kroz oba GitHub CI workflow-a na novom SHA-u.

Datirani rezultati ispod opisuju raniju proveru; status novog merge-a treba proveravati na njegovom konkretnom SHA-u.

Serverski testovi pokrivaju kombinovanje osobina, uklanjanje kriterijuma i reset, pretragu bez naziva, neispravan unos, nedostajuće metapodatke, prava pristupa, opcije samo iz dostupnih laboratorija i limit nakon filtriranja. Frontend testovi proveravaju slanje kombinacije, uklanjanje pojedinačnih izbora, reset koji zadržava naziv, nedostupnost filtera i zaštitu od zastarelih odgovora.

```powershell
dotnet test backend/Laboratories.Tests/Laboratories.Tests.csproj --configuration Release
cd frontend
npm test
npm run build
```

Rezultat provere 7. novembra 2026:

- Frontend: svih **91 testova prolazi**, kao i produkcioni build.
- Serverska aplikacija i `Laboratories.Tests` uspešno su kompajlirani u Release konfiguraciji.
- Direktnim NUnit izvršavanjem svih **236 serverskih testova**, **235 prolazi**. Svi LAB-05 testovi prolaze. Jedini pad je `ReviewAuthorizationTests.Approve_WithoutRegisteredPolicy_DeniesBeforeDatabase(True,Forbidden)` (očekivano 403, dobijeno 401), već evidentiran u prethodnoj [LAB-05 dokumentaciji](LAB-05-search.md).
- Standardni VSTest u ovom ograničenom okruženju nije uspeo da se poveže sa svojim test procesom. Zato je za proveru korišćen privremeni NUnit runner unutar ignorisanog `obj` direktorijuma; projektne zavisnosti i izvorni kod testova nisu menjani radi tog pokretanja. Paketi su obnovljeni iz postojećeg lokalnog NuGet keša.
