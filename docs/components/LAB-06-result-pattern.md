# LAB-06: rezultati umesto eksplicitnih izuzetaka

## Obim i osnova

Grana: `fix/LAB-06-result-pattern`, od `origin/main` na commitu `56772165`.
Ovaj posao obuhvata isključivo preduslove. Ne menja metode metapodataka,
kreiranja revizija, njihove modele, katalog, pravila autorizacije ni frontend.
Nema novih migracija ili paketa.

Eliminacioni kriterijum iz dostavljenog izvoda odnosi se na neobrađene izuzetke
i nepredvidivo ponašanje. To nije dokaz da je svaki `catch` zabranjen ili da
middleware ima poseban izuzetak od pravila. Hvatanje očekivanih grešaka baze
zadržano je na granici infrastrukturnog adaptera.

## Šta je promenjeno, fajl po fajl

1. `backend/Platform.LaboratoryPersistence/Application/PrerequisiteStoreResult.cs`
   definiše LAB-06 rezultat: `IsSuccess`, `Value`, `Success(value)` i `InvalidInput`.
   Konstruktor je privatan; neispravan ulaz ne može slučajno da se predstavi kao uspeh.
2. U `backend/Platform.LaboratoryPersistence/Application/StorageContracts.cs`
   menjaju se samo dva potpisa interfejsa `ILabPrerequisiteStore`:
   `AddAsync` sada vraća `Task<PrerequisiteStoreResult<bool>>`, a
   `RunInPrerequisiteLockAsync<T>` vraća `Task<PrerequisiteStoreResult<T>>`.
   Ugovori `ILaboratoryStore` i `ILaboratoryMetadataStore` ostaju neizmenjeni.
3. U `backend/Platform.LaboratoryPersistence/Infrastructure/Persistence/PostgresLaboratoryStore.cs`
   overload `AddAsync(Guid, Guid, ...)` umesto `throw ArgumentException` vraća
   `InvalidInput` za samopreduslov i prazne ID-jeve, pre dodavanja EF entiteta i pristupa bazi.
   Posle uspešnog upisa vraća `Success(true)`.
   `RunInPrerequisiteLockAsync` umesto `ThrowIfNull` vraća `InvalidInput` za praznu funkciju,
   pre otvaranja transakcije. Postojeći advisory lock, njegov ključ i ponašanje unutar
   već otvorene transakcije nisu promenjeni. Rezultat poziva samo se obavija u `Success`.
4. `backend/Platform.Prerequisites/Infrastructure/LabPrerequisiteStoreAdapter.cs`
   proverava oba nova rezultata. Neuspeh skladišta ili zaključanog poziva ne sme postati
   `Added`, već `Failure(InvalidPrerequisite)`. Provera duplikata, obilazak grafa i
   provera ciklusa i dalje su u istoj zaključanoj transakciji.
   Filter za EF-ov `InvalidOperationException` sada prepoznaje i unutrašnji
   `DbUpdateException`; takva infrastrukturna greška se pretvara u `StorageUnavailable`.
5. `backend/Platform.Prerequisites/Infrastructure/InMemoryPrerequisiteRepository.cs`
   odbija `null` ulaz za dodavanje i uklanjanje i prazan ID pri čitanju kroz
   postojeći `Failure(InvalidPrerequisite)`, bez promene kolekcije.
6. `backend/Platform.Prerequisites.Tests/LabPrerequisiteStoreAdapterTests.cs`
   usklađuje testne implementacije interfejsa i dodaje provere da neuspešan Result
   iz upisa ili zaključavanja ne postane uspeh. Test za obavijenu grešku baze
   proverava dodavanje, uklanjanje i čitanje.
7. `backend/Platform.Prerequisites.Tests/PrerequisiteStoreResultTests.cs`
   proverava neispravne ulaze bez dostupnog servera: samopreduslov, oba prazna ID-ja
   u odvojenim slučajevima, praznu funkciju i neispravan ulaz memorijskog repozitorijuma.
   Proverava se i odsustvo praćenih upisa i otvorene transakcije.
8. `backend/Platform.Prerequisites.Tests/PrerequisiteDatabaseTests.cs`
   usklađuje proveru postojećeg transakcionog zaključavanja: prvo zahteva uspešan
   Result, zatim proverava stvarnu vrednost zaključavanja. Test nije uklonjen ili oslabljen.
9. U `backend/Platform.LaboratoryPersistence.Tests/LaboratoryPersistenceIntegrationTests.cs`
   menja se samo LAB-06 test `SelfPrerequisiteRejected` i njegov potreban `using`.
   Umesto očekivanja namernog `ArgumentException` zahteva se neuspešan Result,
   odsustvo praćenog upisa i odsustvo veze u bazi. Metadata i revision testovi nisu menjani.

## Tok greške i API ponašanje

```text
Neispravan LAB-06 ulaz
  -> PrerequisiteStoreResult.InvalidInput
  -> PrerequisiteRepositoryResult.Failure(InvalidPrerequisite)

Očekivana greška PostgreSQL/EF/timeout
  -> postojeći catch u adapteru
  -> PrerequisiteRepositoryResult.Failure(StorageUnavailable)
  -> postojeći API odgovor 503
```

Domenski `LabPrerequisite.Create` i API već proveravaju samopreduslov i prazne
ID-jeve kroz rezultate/400; taj kod nije menjan. Duplikati i ciklusi ostaju 409,
uspešno dodavanje 201, uklanjanje 204, zabrane pristupa i ponašanje zaključanih
laboratorija ostaju prema postojećem API-ju. Skladište je infrastrukturni detalj;
njegov novi rezultat je mapiran u postojeći javni repository rezultat.

Ne uklanjaju se testovi koji simuliraju grešku eksterne biblioteke kroz faulted
Task. Oni dokazuju da adapter pretvara takvu grešku u Result. Otkazivanje operacije
zadržava postojeću .NET semantiku i postojeće testove propagiranja
`OperationCanceledException`. Neočekivana programska greška se ne maskira kao
uspeh ili prazna lista. Ove dve politike nisu tvrdnja da je asistent na predmetu
odobrio sve kategorije izuzetaka; za strožu zabranu potrebno je zasebno razjašnjenje.

## Provere

Lokalno provereno 5. 12. 2026:

- Build cele `SecurityLab.slnx`: 0 grešaka. Postoje upozorenja zavisnosti/zastarelih API-ja van ovog obima.
- Kompletna LAB-06 skripta sa izolovanim podešavanjima procesa: 97/97 prošlo, 0 preskočeno,
  uključujući pet testova baze i PostgreSQL HTTP test.
- Zajednička kolekcija `Platform.LaboratoryPersistence.Tests`: 9/9 prošlo, 0 preskočeno,
  u dodatnom zasebnom privremenom kontejneru.
- `git diff --check`: bez grešaka.
- Poređenje sa osnovom potvrđuje da je sav kod zajedničkog skladišta pre LAB-06
  overload-a `AddAsync(Guid, Guid, ...)` neizmenjen, kao i svi ugovori pre
  `ILabPrerequisiteStore`. To obuhvata metapodatke i revizije.
- Nema `throw`/`ThrowIf` u aplikativnom `Platform.Prerequisites` niti u dva LAB-06 kontrolera.
  Preostali takvi izrazi u zajedničkom fajlu pripadaju drugim metodama i nisu menjani.

Dokazi su u `TestResults/prerequisites-postgres-bd94b3e20d3f4386abb1ed098d88bf9e/prerequisites-postgres.trx`
i `TestResults/lab06-result-compat/legacy.trx`. Ovo nisu rezultati novog GitHub CI-ja.

Iz korena projekta:

```powershell
dotnet build backend/SecurityLab.slnx --configuration Release
./scripts/test-prerequisites-postgres.ps1
git diff --check
```

Za mašinu sa lokalnim `.env` koji podešava razvojnu bazu, postojeći test
`Development_WithoutDatabase_UsesInMemoryRepository` može da izabere pogrešan
adapter. U ovom radu nije menjan test registracije ni `.env`. Pre poziva skripte
može se samo za testni proces postaviti `ConnectionStrings__Authoring` i
`ConnectionStrings__Identity` na razmak, uz obavezno čuvanje i vraćanje prethodnih
vrednosti u `finally`. Pojedinačni testovi sa stvarnom bazom dobijaju zasebnu testnu
konekciju. To nije promena konfiguracije projekta.

Skripta pravi i uklanja samo svoj privremeni kontejner i zahteva da svi LAB-06
testovi prođu, bez preskakanja. Testovi proveravaju i cikluse pri istovremenim
upisima, PostgreSQL HTTP tok, zabranu pristupa i nedostupno skladište.

## Pre PR-a i spajanja

Pregledati diff zajedničkih fajlova zajedno sa vlasnikom skladišta i koleginicom
koja radi `fix/LAB-02-result-pattern`. Izmene metadata/revision metoda iz njihove
grane ne prepisivati ovim radom. Pre spajanja preuzeti tada najnoviji `main`,
razrešiti eventualne konflikte uz očuvanje obe namere i ponoviti build i testove.
Zahtev za pregled i merge su zasebni koraci; ovaj lokalni rad sam ne objavljuje PR.
