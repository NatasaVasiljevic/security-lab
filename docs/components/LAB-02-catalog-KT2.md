# LAB-02: metapodaci u katalogu - KT2, Osoba 5

## Obim

Katalog izlaže naziv (`title`), cilj (`objective`), težinu (`difficulty`), tip (`type`) i oznake (`tags`) kroz `GET /api/catalog/` i `GET /api/catalog/{id}`. Naziv i ID pripadaju postojećoj LAB-01 laboratoriji. Ostala četiri polja čitaju se preko `ILaboratoryMetadataStore` za isti ID, bez stvaranja novog identiteta ili tabele.

Ova dopuna proverava postojeće ponašanje; ne menja API ugovor, pravila vidljivosti, pretragu, filtere, preduslove ni implementaciju baze osobe 2. Postojeći izuzeci drugih delova nisu predmet ove dopune. Novi testni slučajevi ne uvode eksplicitni `throw`.

## Dokazi i pokrivenost

| Zahtev | Kod / dokaz |
| --- | --- |
| Pet tačnih vrednosti u spisku i detaljima | `Platform.Tests/CatalogMetadataContractTests.cs`: `Catalog_PreservesAllMetadataAndAccessRules`, za nastavnika i studenta |
| Student ne vidi nacrt; nastavnik kursa ga vidi | Isti test, odvojeni slučajevi za `Draft` |
| Korisnik van kursa ne vidi objavljenu laboratoriju | Isti test, uloga `None`: prazan spisak i 404 za detalje |
| Nepostojeći ID daje 404 | Isti test, zasebno za studenta i nastavnika |
| Upis i izmena vidljivi u oba odgovora kataloga | `Laboratories.Tests/LaboratoryMetadataCatalogTests.cs`: upis → spisak/detalji → izmena → spisak/detalji |
| Stvarni PostgreSQL | Postojeći `scripts/test-metadata-postgres.ps1`: zasebna privremena baza, tri okruženja; skripta zahteva svih sedam slučajeva bez preskakanja |
| DFD | DFD odeljak u `LAB-02-team-diagrams.md`, ažuriran prema toku čitanja i upisa |

Putanje testova u tabeli su relativne u odnosu na `backend/`. Test sa privremenim podacima proverava i da cilj dolazi iz metadata skladišta, iako javni sadržaj ima drugačiji cilj. Time se proverava stvarno povezivanje izvora, ne samo prisustvo JSON ključa.

## Kontrolisani neuspeh čitanja kataloga

`CatalogService` koristi `ReadMetadataAsync` i vraća `CatalogReadResult<T>`. Nedostajući metapodaci zadržavaju postojeće ponašanje: izostavljanje iz spiska i 404 za detalje. Neispravni sačuvani metapodaci i očekivane greške skladišta daju generički 503, bez detalja infrastrukture i bez delimične liste predstavljene kao uspeh. Otkazan zahtev daje status 499. Neočekivane programske greške se ne skrivaju opštim hvatanjem izuzetaka.

Detalji prvo prolaze istu proveru vidljivosti, a zatim čitaju samo laboratoriju sa traženim ID-jem. Uspešan JSON odgovor, filteri i pravila pristupa ostaju isti. Zajednički ugovori i implementacije skladišta nisu menjani.

`Platform.Tests/CatalogReadFailureTests.cs` proverava neuspešne rezultate, greške zavisnosti, odsustvo detalja baze u HTTP odgovoru, nečitanje metapodataka za nedozvoljene detalje, otkazivanje i čitanje samo traženog ID-ja. Test restauracije neispravnih zapisa koristi stvarni `PostgresLaboratoryStore` sa EF InMemory providerom; taj test nije PostgreSQL test. Postojeća PostgreSQL skripta zasebno proverava upis i izmenu kroz HTTP.

## Ponovljive provere

Lokalno provereno 1. 12. 2026. na grani `feature/LAB-02-catalog-api`: 40 testova sa filterom `Catalog` u `Platform.Tests` i svih 7 slučajeva postojeće PostgreSQL skripte prolaze, bez preskakanja. Dokazi ove provere: `TestResults/catalog-kt2/catalog.trx` i `TestResults/metadata-a8813a383c4e4f8d9d217d8beaa66c30/metadata.trx`. To su lokalni rezultati, ne potvrda novog GitHub CI izvršavanja ili cele testne kolekcije projekta.

Testni tok sada izričito vezuje testno skladište, tako da razvojni `.env` ne može da preusmeri ovaj tok ka lokalnoj bazi. U PostgreSQL slučajevima koriste se pravi adapteri; zasebni postojeći testovi registracije ostaju. Zaštitna provera ciljne testne baze je zadržana.

Iz korena projekta, uz .NET 10:

```powershell
dotnet test backend/Platform.Tests/Platform.Tests.csproj --configuration Release --filter FullyQualifiedName~Catalog
```

Za proveru stvarne baze otvoriti Docker Desktop i pokrenuti:

```powershell
./scripts/test-metadata-postgres.ps1
```

Skripta sama pravi i uklanja svoj testni kontejner i vraća promenljive procesa. Nije potrebno pokretati postojeću razvojnu bazu. Rezultati su u `TestResults/metadata-*/metadata.trx`. Preskočen PostgreSQL test se ne računa kao potvrda rada sa bazom. Testovi koriste zajednički privremeni MFA sertifikat; za učitavanje sertifikata proces mora imati odgovarajuća lokalna prava.

## Scenario demonstracije

Preduslov: aplikacija pokrenuta prema README-u, sintetički aktivni nalozi nastavnika i studenta istog kursa i dve laboratorije sa metapodacima: jedna objavljena, druga nacrt. Pripremu podataka i objavljivanje obavljaju odgovarajući delovi tima. Ne koristiti stvarne studentske podatke ili lozinke. Za stvarni tok ne koristiti frontend `mock` režim.

1. Prijaviti nastavnika kursa. U stvarnom API odgovoru za spisak i detalje pokazati ID i svih pet metapodataka. Nastavnik može videti i nacrt kursa.
2. Kroz postojeći API/formu osobe 4/6 izmeniti cilj ili oznake. Ponovo učitati spisak i detalje: vrednosti su izmenjene, ID i naziv laboratorije ostaju isti ako naziv nije zasebno menjan.
3. Prijaviti studenta istog kursa. Pokazati pet polja objavljene laboratorije u katalogu i njenim detaljima. Nacrt se ne pojavljuje u spisku.
4. Direktno zatražiti detalje nacrta kao student: očekuje se 404. Ponoviti za nepostojeći GUID: takođe 404, bez otkrivanja nedozvoljene laboratorije.
5. Pokazati rezultate testova i DFD: katalog čita skladište osobe 2, a postojeća politika proverava šta korisnik sme da vidi. Status otključavanja i studentski ekran pripadaju drugim članovima tima.

Ovaj scenario opisuje očekivanu demonstraciju; prolazak API testova nije tvrdnja da je ručna demonstracija u pregledaču već izvedena.
