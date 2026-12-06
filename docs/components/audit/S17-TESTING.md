# S-17: regresije i izvrsni dokazi

Autor: Nikola Zekovic (`nikolazekovic`), Tim 12.
Azurirano: 04.12.2026. Osnova integracije:
`main 1070f00289045fe47dfa66e53f45182473d51fd3`.

## Uskladjivanje sa main-om

- Main je spojen u postojecu S-17 granu, bez prepisivanja istorije.
- Runner zadrzava svih devet PostgreSQL fixture-a sa main-a i dodaje
  `AuditRegressionPostgresTests`: ukupno deset, bez duplikata.
- Jedini ID kontejnera je `AUDIT_TEST_CONTAINER_ID`, kao na main-u.
- Sacuvani su evidence self-test na pocetku, `run-context.json` pre testova
  i `write-s17-evidence.ps1` u finally.
- Retry HTTP test koristi `FindEventAsync` iz `AuditStoreTestExtensions`;
  ocekuje se novi Result ugovor, a ne stari povratni `AuditEvent`.
- Identity metode u matrici prate reorganizaciju iz #262:
  `Services.Audit`, `Integration.Audit` i `Integration.Accounts`.

Poseban S-17 restore test je uklonjen. T13 koristi
`AuditBackupRestoreTests.Restore_FullDatabaseArchive_PreservesAuditAndBusinessStateOrRejectsCorruption`
iz [#269](https://github.com/owlCoder/security-lab/pull/269).
Ne menjamo Acov test i ne tvrdimo da on proverava nase ranije dodatne
CONNECT/post-restore bootstrap uslove. Eventualno prosirenje pripada dogovoru
sa njegovim vlasnikom, a ne drugoj paralelnoj implementaciji.

## Matrica

[`s17-matrix.json`](../../../scripts/audit/s17-matrix.json) navodi
82 razlicite obavezne metode, ne samo imena fixture-a.

| Grupa | Izvrsni dokaz / dopuna |
| --- | --- |
| T01 | OPS-01/OPS-02: startup, DI scope i paralelni konteksti; nije OPS-05 |
| T02 | Akter, UTC, novi Identity login/logout testovi i LabVisibility zapisi |
| T03 | Katalog, allowlist, odsustvo tajni i granice detalja |
| T04 | Bezbedni logovi i LabVisibility zapis bez sadrzaja kljuca |
| T05 | Runtime zabrane i append-only trigger |
| T06 | Retry, rollback i otkazivanje; `AuditStoreFailureTests` za Unavailable/Invalid rezultate i S-15 zabranu slanja strane bez zapisa |
| T07 | K/L izolacija, S-14 PostgreSQL ruta, S-15 Access tok i izolacija login istorije po nalogu |
| T08 | S-15 opoziv clanstva/delegacije i istek prema serverskom satu |
| T09 | HTTP/DB korelacija i izolacija paralelnih scope-ova |
| T10 | Jedan zapis po odbijanju, kvar audita i odbijanje nepoznate LabVisibility akcije pre baze |
| T11 | Filtri/paginacija; `PostgresAccountLoginEventReaderTests`; `AuditLoginIndexTests` proverava indeks stvarnog SQL upita |
| T12 | Production nema test probe niti pravo iz razvojnog headera |
| T13 | OPS-01/OPS-04/OPS-10: migracije, istorija/indeks, process health i Acov pravi backup/restore, ukljucujuci ostecenu arhivu |

Login indeks je proveravan nad sintetickim profilom iz njegovog testa;
to nije tvrdnja o produkcijskim performansama. Health potvrduje odgovor
procesa, ne spremnost baze.

Obavezna metoda koja je obrisana ili potpuno isfiltrirana daje NotVerified,
cak i kada drugi test iz iste klase prolazi. Sve prijavljene parametarske
varijante moraju proci. `namedCases` eksplicitno povezuje NUnit `SetName`
slucajeve sa C# metodom i zahteva svaki navedeni slucaj, u odgovarajucem
fixture-u. Za ostale parametarske metode matrica ne otkriva brisanje jedne
varijante ako ista metoda i dalje ima druge izvrsene varijante.
Definicija bez rezultata daje MissingResult i obara i pripadajucu grupu.
Pad drugog modula obara zbirni rezultat, bez izmisljenog pada Audit grupe.

Izvestaj cuva imena metoda/slucajeva, TRX putanje, ishode, commit, UTC vreme
i dirty oznaku; ne kopira stdout/stderr, HTTP tela ili connection stringove.

## Pokretanje

Uz .NET 10, PowerShell 7.4+ i Docker u Linux containers rezimu, iz korena:

```powershell
dotnet build backend/SecurityLab.slnx --configuration Release
pwsh ./scripts/audit/test-postgres.ps1 -NoBuild
```

Ovo je isti Audit korak koji izvrsava backend CI. Pokrece ceo solution,
ukljucujuci Identity Docker integracije, pa proverava obavezne PostgreSQL
klase i S-17 metode. Rezultati su u ignorisanom `TestResults/audit-s09-*`;
CI ih cuva kao artifact i pri padu.

Provera samog evidence guard-a, bez baze:

```powershell
pwsh ./scripts/audit/test-s17-evidence.ps1
```

Postoji 20 guard scenarija. `missing-result` i `other-module-failed`
zadrzavaju prolazan obavezni test i proveravaju tacnu poruku u `problems`.
Named-case provere pokrivaju nedostajuci, preskocen, pao slucaj,
slucaj bez rezultata i pogresan fixture. Obican rezultat metode ne moze
zameniti njene obavezne imenovane slucajeve.

## Provera 04.12.2026.

- Release build celog `backend/SecurityLab.slnx` prolazi bez gresaka.
  Ponovljeni build prijavljuje postojeca upozorenja iz drugih modula
  (zastareli metadata atributi i nullable Identity test).
- Audit bez Docker-a: 631 prosao, 0 palo, 81 PostgreSQL test preskocen;
  ukupno 712. Ovi brojevi nisu dokaz izvrsavanja PostgreSQL testova.
- Evidence guard: svih 20 scenarija proslo.
- Ciljana `CourseAuditViewQueryServiceTests` klasa: 34 prosla, bez padova
  i preskakanja; ukljucuje svih pet imenovanih slucajeva.
- Lokalni Windows testovi zahtevaju pristup privremenom MFA sertifikatu;
  ponovljeni prolaz van sandbox-a je uspesan.
- [CI run 47415468829](https://github.com/owlCoder/security-lab/actions/runs/47415468829)
  za head `e275bd437d7ae1e4269bce3778db66ea7656ec81` (probni merge SHA
  `17f3178703f31d8eac205aadc0e74a24b0fd09d2`): build je prosao;
  svih 712 Audit testova je proslo, bez padova i preskakanja, uz Docker.
- Backend korak je zatim pao pri izradi S-17 dokaza: NUnit `SetName`
  zamenjuje ime metode u TRX-u, pa T06 nije prepoznao
  `Query_WithoutConfirmedRecordedEvent_WithholdsThePage`.
- Matrica sada eksplicitno navodi svih pet imenovanih slucajeva te metode.
  Lokalni ponovni obracun nad istih 18 CI TRX fajlova prolazi: nema
  problema, nedostajucih metoda ili imenovanih slucajeva; T06 i zbirni
  status su Partial samo zbog dokumentovanih preostalih granica.
- Provera svih deset obaveznih PostgreSQL fixture-a iz runner-a takodje
  prolazi nad sacuvanim CI rezultatima.
- Ova lokalna provera je zatim potvrdjena u CI-ju:
  [CI run 47419599976](https://github.com/owlCoder/security-lab/actions/runs/47419599976)
  za head `83406ff55d03ac5b22fd04d2c2cc7afb498cdd68` (04.12.2026) zavrsen je
  uspesno. Backend korak je izradio S-17 dokaze (T06, T07, T08 i T11 Partial
  samo zbog dokumentovanih preostalih granica, ostale grupe Passed) i ispisao
  `Audit PostgreSQL fixtures passed`. PR #221 je spojen u `main`
  04.12.2026. kao `91cb7df3`.

## Result pattern i preostale granice

Ova osnova sadrzi #341 (domen), #347 (store), #374 (login indeks) i
[S-07 #492](https://github.com/owlCoder/security-lab/pull/492), spojen
04.12.2026. Zavrsni regresioni/CI prolaz iz
[#336](https://github.com/owlCoder/security-lab/issues/336) zato treba
izvrsiti nad ovom integracijom, a ne ponavljati broj testova od 24.11.

S-14 ruta i S-15 zasticeni query su na main-u; #182 je spojen.
Otvorene granice u matrici odnose se na stvarnu dodelu nastavnika/asistenata,
prihvatanje efektivnih prava u okruzenju i produkcijsko merenje opterecenja.
Nije otvorena stara tvrdnja da S-14/S-15 kod uopste nije spojen.
IDN-03 rollback dokaz ne dokazuje automatski transakcije svakog drugog proizvodjaca.

Zbirni status zato moze biti Partial i uz sve prosle testove.
`-RequireComplete` odbija takav izvestaj; nijedan preskocen/nedostajuci
obavezni test ne pretvara se u uspeh.
