# LAB-01 / LAB-07: modul laboratorija, KT2

**Tim:** 14. **Pregled implementacije:** `main` osnova `e56aafce`, 5. decembar 2026. **Dopuna:** Visnja Maksimovic, LAB-01 domen, audit i zajednicki pregled. **Dopuna LAB-07 backend:** Lana Gojkovic, osnova `8998b9fe`, 5. decembar 2026 (PostgreSQL prevodi, audit prevoda, seed).

**Clanovi tima i delovi:** Predrag Radovanovic (LAB-01 API), Visnja Maksimovic / PR 107/2021 (LAB-01 domen i audit), Gordana Petrovic (LAB-01 skladiste), Natasa Sojic (LAB-01 prava prijava), Marija Krsmanovic (LAB-07 frontend i pristupacnost), Lana Gojkovic (LAB-07 backend, lokalizacija).

Dokument povezuje implementirane delove i navodi preostale integracije. Prijava, LAB-07 backend, frontend i skladiste imaju zasebne autorske odeljke. Rezultati testova imaju svoj datum i obuhvat; raniji rezultat ne predstavlja novu proveru cele aplikacije na gore navedenoj osnovi. Preostali uslovi za demonstraciju navedeni su u odeljku "Zavrsna demonstracija i otvorene integracije".

## Odgovornosti i trenutno stanje

| Deo | Implementacija i granica odgovornosti |
| --- | --- |
| Host | `Program.cs` registruje Laboratories, LabLocalization, Identity, Access, Audit i skladista. `LaboratoriesModule` povezuje LAB-01 servise i rute. |
| LAB-01 domen | `Laboratory.Create` generise `Guid` i UTC vreme. `Rehydrate` obnavlja sacuvani identitet. Naslov je obavezan, trimovan, do 200 znakova. `Rename` menja samo naslov; ID, kurs, status, autor i vreme ostaju isti. Validacija vraca `LaboratoryResult`, bez bacanja izuzetaka. |
| LAB-01 aplikacija | `LaboratoryService` proverava clanstvo na kursu, vlasnistvo, domen i rezultat upisa; zatim belezi ishod kreiranja/preimenovanja kroz `ILaboratoryMutationAudit`. Citanje za studente zavisi i od objavljenog javnog sadrzaja. |
| LAB-01 HTTP | `LaboratoriesEndpoints`: kreiranje, citanje, preimenovanje, pretraga i razvojno listanje. Centralni ACC middleware i lokalni filter prethode servisu. Kanonska putanja je `/api/laboratories`, alias LAB-01 je `/api/labs`. |
| Skladiste | `ILaboratoryRepository`: memorija ili PostgreSQL adapter preko `Platform.LaboratoryPersistence` (Tim 20). Izbor u hostu zavisi od `ConnectionStrings:Authoring`; bez nje je memorija samo u Development-u, inace odbijajuce skladiste. |
| LAB-07 | `GetLabContent`, `AddLabLocalization`, `StoredLabRevisionReader` i centralne politike. Tekst na srpskom dolazi iz REV snapshot-a; prevod na engleski je vezan za istu reviziju i evaluator. Prevodi su u PostgreSQL-u (`lab_localization.translations`), a uspesan prevod ima audit zapis `laboratory.translation.added`. Detalji u odeljku Lane ispod. |
| Audit | `IAuditWriter` je postojeci centralni writer. Novi LAB adapter salje dva kataloska dogadjaja, samo sa identifikatorima i kodom ishoda. Aktera, vreme i korelaciju odredjuje centralni Audit. |
| Frontend | React forme i prikaz sadrzaja koriste postojece API klijente i CSRF. Podrazumevano se salje prava sesija. Detalji i individualni doprinos su u odeljku ispod. |

### Prijava i provera prava (Natasa)

LAB-01 rute koriste pravu IDN sesiju, isto kao katalog i LAB-07. Fake identitet (`X-Test-User`) postoji samo u testovima: ukljucuje se izricito podesavanjem `Laboratories:UseTestIdentity=true`, i to samo u Development-u.

| Deo | Uloga |
| --- | --- |
| `SessionLabIdentityContext` | LAB port `IIdentityContext` nad proverenom IDN sesijom. Bez sesije, sa nedovrsenim MFA ili praznim ID-em korisnik je neprijavljen, bez izuzetka. Globalne uloge nema (`Role = null`). |
| `SessionAccessDecision` | Podrazumevano odbijanje: neprijavljen -> `Unauthenticated` (401), nepoznata radnja -> `UnknownAction` (403). Poznata radnja prijavljenog korisnika ide dalje; ulogu na kursu i vlasnistvo proverava `LaboratoryService` (LAB-03). Ishod je uvek `AccessResult`. |
| `CatalogModule.RequiresSession` | Za katalog i LAB rute sesija se proverava pre centralnog ACC-05, da bi subjekat bio poznat. |
| `LaboratorySubjectProvider` | Uz pravu sesiju subjekat dobija stvarni status naloga preko `LabCaller` (IDN-03); blokiran ili arhiviran nalog centralni ACC-05 odbija. |
| `LaboratoriesModule` | Bira implementaciju: u aplikaciji prava sesija; fake samo uz `Laboratories:UseTestIdentity=true` u Development-u. |
| `LaboratoryDemoSeed` | Development demo (`LabDemo:Enabled` u launch profilu): laboratorija `77777777-...` nastavnika teacher@example.com na demo kursu. |

```mermaid
sequenceDiagram
  participant B as Browser
  participant S as SessionCheck (IDN)
  participant A as ACC-05
  participant F as LAB filter
  participant L as LaboratoryService (LAB-03)
  B->>S: zahtev, kolacic sesije, CSRF za izmene
  S-->>B: 401 ako sesija nije vazeca
  S->>A: proverena sesija
  A->>A: subjekat i status naloga (LabCaller)
  A-->>B: 401 / 403 (neaktivan nalog, nepoznata radnja)
  A->>F: dozvoljeno
  F->>L: SessionAccessDecision: Allow
  L-->>B: 200 / 201 ili 403 / 404 (kurs, vlasnistvo)
```

Odluke:

- Nema globalne uloge iz klijenta: specifikacija razlikuje status naloga od uloge na kursu, a uloga iz zaglavlja bila bi eskalacija privilegija.
- Student koji pokusa da preimenuje tudju laboratoriju dobija 404, ne 403, pa ne saznaje da laboratorija postoji.
- Sa pravom sesijom `ServerAuditContextProvider` dobija stvarnog aktera, pa se uspesi kreiranja i preimenovanja upisuju u centralni audit.
- Test Tima 8 (`Kt1Factory`) ukljucuje test identitet jednom linijom, dogovoreno sa Bojanom Kovacic (Tim 8).

Testovi: `SessionIdentityAndAccessTests` (11), `LaboratoriesSessionHttpTests` (7), `LaboratoryDemoSeedTests` (2). Pokretanje i demo: README, sekcija „LAB module – running and demo“.

Ogranicenja: nastavnik mora imati MFA (US-19), pa prva prijava trazi podesavanje authenticator aplikacije. U Development-u clanstvo na kursu je demo memorija iz `Program.cs`; van njega dolazi iz ACC-02 (`AccCourseMembership`, #299).

Upotreba AI alata: AI asistent (Claude) mi je pomagao da razumem postojeci kod i integraciju sa drugim modulima (IDN sesija, ACC-05, LAB-03) i predlagao kako resenje i testovi treba da izgledaju. Izmene sam realizovala, pregledala i prilagodila stanju na `main` grani, pokrenula testove i rucno proverila tok kroz aplikaciju.

Napomena o atribuciji nakon [PR #468](https://github.com/owlCoder/security-lab/pull/468): LAB-01 podrazumevano cita proverenu IDN sesiju kroz `SessionLabIdentityContext`; ranije ogranicenje sa `AnonymousIdentityContext` vise ne opisuje taj tok. Eksplicitni razvojni fake ostaje poseban slucaj: `X-Test-User` ne postaje Audit akter. Centralni Audit aktera uzima iz IDN sesije, pa fake bez odgovarajuce sesije nije dokaz stvarnog korisnika koji je pokusao izmenu.

## Arhitektura stvarne implementacije

```mermaid
flowchart TB
  UI["React: forme i prikaz"] --> API["Platform.Api: routing, CSRF, Access"]
  API --> LAB["LaboratoriesEndpoints i lokalni LAB filter"]
  LAB --> SVC["LaboratoryService"]
  SVC --> MEMBERS["ICourseMembership / LAB-03 politike"]
  MEMBERS --> ACC["Development/Testing: memorija; ostala okruzenja: AccCourseMembership"]
  SVC --> PUBLIC["ILabPublicContentReader / LabVisibility"]
  SVC --> DOMAIN["Laboratory / LaboratoryResult"]
  SVC --> REPO["ILaboratoryRepository"]
  REPO --> MEM["InMemoryLaboratoryRepository"]
  REPO --> PG["PostgresLaboratoryRepository / Tim 20"]
  PG --> AUTHORING[("Authoring baza: laboratorije i interni LAB brojac")]
  SVC --> MA["ILaboratoryMutationAudit / LAB adapter"]
  SVC --> DA["ILabAccessAudit / postojeca odbijanja LAB-03"]
  MA --> AUD["IAuditWriter: katalog, akter, vreme, korelacija"]
  DA --> AUD
  AUD --> AUDDB[("Audit baza")]
  API --> LOC["LabLocalizationEndpoints"]
  LOC --> LC["LabCaller / proverena sesija i Access"]
  LOC --> USE["GetLabContent / AddLabLocalization"]
  USE --> RR["StoredLabRevisionReader"]
  RR --> REV[("Laboratories baza: REV snapshot i objava")]
  USE --> TR[("Prevodi: PostgresLabLocalizationRepository<br/>lab_localization.translations")]
  USE --> LA["ILocalizationAudit / AuditLocalizationAudit"]
  LA --> AUD
  IDN["IDN sesija"] --> LC
  IDN --> AUD
  IDN -->|"SessionLabIdentityContext"| LAB
  REV -.->|"objava jos nije povezana"| PUBLIC
```

Domen ne zavisi od HTTP-a, Audit-a ili baze. Servis orkestrira slucaj upotrebe preko portova; adapteri pozivaju centralne ugovore. Dodavanje audit-a ne menja `ILaboratoryRepository`, URL-ove ni JSON ugovor API-ja.

LAB-01 laboratorije i interni brojac koriste `Platform.LaboratoryPersistence` i `ConnectionStrings:Authoring`. Zvanicne REV revizije, snapshot i objave koriste `Platform.Laboratories` i `ConnectionStrings:Laboratories`. To su odvojeni konteksti i konfiguracije; mogu biti smesteni u istoj PostgreSQL bazi. Isprekidana veza REV -> LabVisibility oznacava preostalu integraciju: objava kroz REV trenutno ne poziva `ApplyLabPublication`, a registrovani izvor je `StubLabPublicationSource`.

## DFD: prijava, kreiranje, prevod i prikaz

```mermaid
flowchart LR
  U["Nastavnik ili student"] --> B["Browser: nepouzdan unos"]
  B -->|"prijava"| LOGIN
  subgraph SERVER["Serverska granica poverenja"]
    LOGIN["IDN: proveri prijavu i sesiju"] --> SESSION[("Sesije i nalozi")]
    SESSION -->|"provereni kontekst"| GUARD
    GUARD["CSRF, identitet, Access i kurs"] -->|"dozvoljeno"| CREATE["LAB-01: validacija, serverski ID, cuvanje"]
    GUARD -->|"odbijeno"| ERROR["401 / 403 ili skriveni resurs 404"]
    CREATE --> LABDB[("Skladiste laboratorija")]
    GUARD -->|"nastavnik kursa i autor"| RENAME["LAB-01: validacija i promena samo naslova"]
    LABDB -->|"postojeca laboratorija"| RENAME
    RENAME -->|"isti ID, kurs, autor i vreme"| LABDB
    LABDB -.->|"isti LaboratoryId; zaseban REV postupak"| PUBLISH["REV: snapshot, odobravanje i objava"]
    PUBLISH --> REVDB[("Revizije i objave")]
    GUARD -->|"nastavnik kursa i autor"| TRANSLATE["LAB-07: prevod nacrta, validacija"]
    REVDB -->|"nacrt i identitet revizije"| TRANSLATE
    TRANSLATE --> TEXT[("Prevodi po RevisionId i jeziku")]
    GUARD -->|"dozvoljeno citanje"| READ["LAB-07: objavljena revizija, izbor sr/en"]
    REVDB --> READ
    TEXT --> READ
    CREATE --> AUDIT["Centralni audit: ishod i identifikatori"]
    RENAME --> AUDIT
    TRANSLATE -->|"sacuvan prevod"| AUDIT
    GUARD -->|"odbijanje kroz Access / LAB-03"| AUDIT
    AUDIT --> EVENTS[("Zasticeno audit skladiste")]
  end
  B -->|"zahtev i kolacic; izmene sa CSRF tokenom"| GUARD
  READ -->|"tekst, isti RevisionId i evaluator"| B
  ERROR --> B
  CREATE -->|"201 ili kontrolisana greska"| B
  RENAME -->|"200 ili kontrolisana greska"| B
  TRANSLATE -->|"201 ili 400/403/404/409"| B
  B -->|"tekst i poruke"| U
```

Dijagram povezuje procese, ne predstavlja jedan atomski poziv: kreiranje LAB-01 ne pravi automatski REV reviziju. Engleski prevod prihvata se samo za nacrt; `GET /content` bira objavljenu REV reviziju i njen evaluator. Bez prevoda vraca se srpski tekst istog snapshot-a. Audit strelice za poslovni ishod odnose se na LAB-01 kreiranje i preimenovanje i na sacuvan LAB-07 prevod (`laboratory.translation.added`). Veza IDN -> LAB-01 guard je prava sesija. Streljice ka odvojenim skladistima prolaze iskljucivo kroz njihove serverske adaptere; browser nema direktan pristup bazama.

## Rute i statusni kodovi

Ovo je pregled postojecih handlera; Predrag dopunjava svoj API doprinos i demonstraciju sa pravom prijavom. Provere pristupa mogu prethoditi validaciji tela/jezika. Zajednicki middleware moze vratiti sopstvene CSRF i tehnicke greske.

| Ruta | Zahtev / rezultat | Statusi |
| --- | --- | --- |
| `GET /api/laboratories/` | Trenutni handler vraca praznu listu; nije katalog laboratorija | 200, 401, 403 |
| `POST /api/laboratories/` | `{ title, courseId }`; 201 sa serverskim ID-em i `Location`. Klijentski ID, autor i status ne postaju domenski podaci | 201, 400, 401, 403, 500 |
| `GET /api/laboratories/{id}` | Laboratorija posle provere kursa/objavljenosti; tudja i nepostojeca imaju isti odgovor | 200, 401, 403, 404, 500 |
| `PATCH /api/laboratories/{id}/title` | `{ title }`; isti ID i nepromenljivi podaci o nastanku | 200, 400, 401, 403, 404, 500 |
| `GET /api/laboratories/search?q=...` | Dozvoljeni rezultati i filteri `difficulty`, `type`, `tag` | 200, 400, 401, 403, 503, 500 |
| `GET /api/laboratories/{id}/content?lang=sr` ili `en` | Ista objavljena revizija i evaluator; bez prevoda povratak na srpski | 200, 400, 401, 403, 404, 500 |
| `POST /api/laboratories/{id}/revisions/{revisionId}/translations` | `{ language, title, description, instructions }`; nastavnik kursa, samo prevod na en za nacrt | 201, 400, 401, 403, 404, 409, 500 |

LAB-01 registruje iste handlere i na `/api/labs`. LAB-07 rute su na kanonskoj putanji. Ne mesati alias sa drugim modulima koji takodje imaju rute pod `/api/labs`.

### LAB-01: oblik gresaka i kodovi (Predrag)

Ugovor zahteva i odgovora, obrazlozenja i rezultati rucne provere toka su u `LAB-01-api.md`. Ovde je pregled za LAB-01 i LAB-05 rute.

| Status | Kada | Telo |
| --- | --- | --- |
| 400 | neispravan zahtev; nista nije promenjeno | `{ "code", "message" }` |
| 401 | pozivalac nije prijavljen (nema ili nevazeca IDN sesija); `X-Test-User` u aplikaciji ne vazi | ProblemDetails `{ "type", "title", "status" }` uz `correlationId` ili `traceId` |
| 403 | pozivalac je prepoznat, ali uloga (ili uloga na kursu pri kreiranju) ne dozvoljava radnju | ProblemDetails, `"title": "Access denied"` |
| 404 | laboratorija ne postoji **ili** pozivalac nema pravo da zna da postoji | `{ "code": "NOT_FOUND", "message" }` |
| 503 | filteri pretrage privremeno nisu dostupni | `{ "code": "FILTERS_UNAVAILABLE", "message" }` |
| 500 | neocekivana greska | ProblemDetails `"Unexpected error"` + `traceId`, bez tipa izuzetka i stack trace-a |

| Kod | Status | Kada |
| --- | --- | --- |
| `INVALID_BODY` | 400 | telo nije JSON, nije `application/json`, vece od 4 KB, prazno ili nije objekat |
| `INVALID_TITLE` | 400 | naslov nedostaje, prazan je ili ima vise od 200 znakova |
| `INVALID_COURSE` | 400 | `courseId` nedostaje ili je prazan `Guid` pri kreiranju |
| `NOT_FOUND` | 404 | laboratorija ne postoji ili nije dostupna pozivaocu |
| `INVALID_QUERY` | 400 | neispravan upit ili filter pretrage |
| `FILTERS_UNAVAILABLE` | 503 | metapodaci za filtere nisu dostupni |

Frontend (`frontend/src/api/labs.ts`) prevodi ove kodove u svoje poruke i ne prikazuje tekst sa servera.

Pravila za LAB-01 rute:

- Tudja laboratorija daje isti 404 i isto telo kao nepostojeca, i za `GET` i za `PATCH`. 403 bi potvrdio da laboratorija sa tim ID-em postoji (enumeracija ID-eva). 403 ostaje za pogresnu ulogu i za kurs na kome nastavnik ne predaje.
- Klijent ne bira `id`, autora, status ni vreme kreiranja; ta polja u telu se ignorisu.
- Prava se proveravaju pre citanja tela. Odbijen zahtev ne menja podatke.
- `{id}` mora biti `Guid`, inace 404.

LAB-01 je povezan sa pravom IDN sesijom od PR-a #468. Tok kreiranje -> citanje -> preimenovanje proveren je sa pravom prijavom 5. decembra 2026. na commitu `a6ab3c50` (nastavnik sa MFA i student, ukljucujuci odbijanja 403/404/401 i lazni `X-Test-User`): tabela u `LAB-01-api.md`, sekcija "KT2: provera sa pravom prijavom". Raniji dokaz sa razvojnim identitetom ostaje istorijski rezultat. Forma za kreiranje (kursevi iz ACC-01) i LAB-07 prikaz iz ekrana (objavljena REV revizija i engleski prevod) traze svoje baze.

## Revizorski zapis kreiranja i preimenovanja (Visnja)

- `laboratory.created` i `laboratory.renamed`: `Success` posle uspesnog upisa; `Denied` za odbijanje identiteta/prava; `Failure` za validaciju, nedostajuci cilj ili neuspesan upis.
- Draft sadrzi opcioni kurs, `laboratoryId` kada postoji i fiksni `reasonCode` za neuspeh. Uspesni dogadjaj zahteva ID laboratorije. Neuspesno kreiranje sa `storage_failed` ne salje generisani, ali nesacuvani ID; postojece preimenovanje moze navesti ID cilja i kada ne uspe. Nema naslova, starog/novog teksta, lozinke, tokena ni identiteta iz klijentskog tela.
- Pri preimenovanju neprijavljenog pozivaoca ili nepostojeceg cilja, nepotvrdjeni ID iz rute ne ulazi ni u `Details` ni u `Resource`. ID poznate laboratorije moze ostati u zapisu kada je cilj vec ucitan, a provera prava ili upis kasnije ne uspe.
- Aktera, UTC vreme i correlation ID dodaje `IAuditWriter` iz proverenog serverskog konteksta. Pozivalac ih ne moze zadati u draft-u.
- Postojeci `access.denied` ostaje zaseban bezbednosni dogadjaj. Odbijanje u LAB-03 servisu zato moze imati i Access zapis i zapis ishoda mutacije; to nisu dva zapisa uspeha niti dve nezavisne zabrane. AUD-06 moze prikazati oba zapisa za isti pokusaj: `access.denied` opisuje odluku pristupa, a `laboratory.*` ishod operacije. Correlation ID povezuje ih sa istim zahtevom, ali nije kljuc za deduplikaciju. Ako centralni middleware odbije pre servisa, nema poziva novog LAB adaptera.
- `Rejected` i `Unavailable` iz writer-a prijavljuju se tehnickim upozorenjem, bez sadrzaja zahteva. Ne predstavljaju se kao sacuvan audit. HTTP rezultat i vec zavrsena promena se ne prepravljaju, u skladu sa postojecim LAB-03 pristupom; nema automatskog ponavljanja mutacije.
- Zapis nije u istoj transakciji sa laboratorijom: prekid procesa izmedju upisa laboratorije i audit-a moze izgubiti audit. Za strogu atomarnost potreban je usaglasen transactional/outbox tok; to nije implementirano ovim dodatkom.
- Centralni ugovor i tacne liste polja/razloga: [IAuditWriter CONTRACTS.md](audit/CONTRACTS.md#laboratory-mutation-producer-lab-01-team-14).
- Po donetoj odluci upis koristi `CancellationToken.None`, po ugovoru centralnog audit-a. Otkazivanje pre zavrsetka skladisne operacije ne predstavlja uspesnu mutaciju.

### Doprinos i organizacija koda (Visnja)

| Deo | Doprinos | PR |
| --- | --- | --- |
| KT1 domen | Dopuna `Laboratory` statusom, autorom i vremenom kreiranja, testovi i dijagrami | [#67](https://github.com/owlCoder/security-lab/pull/67) |
| KT2 domen i audit | `LaboratoryResult`, pravila naslova i nepromenljivi podaci, LAB adapter postojeceg `IAuditWriter`, testovi i zajednicki pregled | [#440](https://github.com/owlCoder/security-lab/pull/440) |
| Dopuna posle review-a | AUD ugovor, izostavljanje nepotvrdjenih ID-eva, dva razlicita dogadjaja pri odbijanju i regresioni testovi | [#467](https://github.com/owlCoder/security-lab/pull/467) |

`Laboratory` odrzava domenska pravila; `LaboratoryService` vodi slucaj upotrebe preko portova; `AuditLaboratoryMutationAudit` mapira ishod na centralni audit ugovor. HTTP, skladiste i centralni writer ostaju u svojim adapterima, a implementacije se povezuju kroz DI. Tako domen nema zavisnost od baze, sesije ili HTTP-a, dok se skladiste i audit mogu zameniti implementacijama istih interfejsa.

### Pretnje, kontrole, testovi i dokaz (LAB-01 domen i audit)

Dokazi D1-D3 su opisani ispod; odnose se na evidentirane lokalne provere, ne na novu proveru zavrsnog `main`-a.

| Pretnja | Kontrola | Postojeci test | Dokaz |
| --- | --- | --- | --- |
| Klijent bira identitet ili vreme nastanka nove laboratorije | `Create` generise ID i koristi serverski `TimeProvider`; nastanak je u UTC-u | `Create_AssignsServerIdentityCourseCreatorStatusAndUtcTime` | D1, D3 |
| Promena naslova menja kurs, autora, vreme, status ili ID | `Rename` menja samo validiran naslov | `Rename_PreservesAllPermanentData` | D1, D3 |
| Prazan, samo razmaci ili predug naslov osteti prethodno stanje | `LaboratoryResult` sa razlogom; stanje ostaje isto pri neuspehu | `Rename_InvalidTitle_ReturnsFailureAndPreservesAllState` | D1, D3 |
| Sadrzaj zahteva ili podmetnuti akter udju u audit | Adapter salje identifikatore i zatvorene kodove; writer dodaje svoj kontekst i odbija nepoznata polja | `Success_WritesOnlyIdentifiers_WithoutCallerSuppliedContext`, `ContentAndForgedActor_AreRejected`, `Success_IsStoredWithTrustedActorTimeAndCorrelation` | D1, D2, D3 |
| Neuspeh upisa se prikaze kao uspeh ili kao postojeci cilj | `Failure`; neuspesno kreiranje ne salje ID nesacuvanog objekta | `FailedStorage_NeverProducesASuccessEvent`, `FailedCreation_OmitsUnpersistedIdFromAuditDraft` | D1, D3 |
| Nepotvrdjeni ID iz rute postane audit referenca | Neprijavljen zahtev i nepostojeci cilj imaju samo odgovarajuci `reasonCode` | `UnauthenticatedRename_OmitsUnverifiedRouteIdFromAuditDraft`, `MissingRenameTarget_OmitsUnverifiedRouteIdFromAuditDraft` | D3; oba slucaja prvo pokazala regresiju, zatim prosla |
| Nedostupan audit ponovi poslovnu promenu ili prikrije neuspeh zapisa | Poslovni rezultat se cuva; `Rejected`/`Unavailable` se tehnicki prijavljuju, bez ponavljanja mutacije | `AuditFailure_DoesNotChangeSuccessfulMutationOrDuplicateIt` | D1, D3; ostaje best-effort ogranicenje |
| Dva zapisa iste zabrane tumace se kao dve razlicite operacije | Jedan Access dogadjaj i jedan ishod mutacije; razlicita namena, ista korelacija | `DeniedMutation_RecordsOneAccessDecisionAndOneOperationOutcome` | D1, D3 |

### Evidentirane provere dopune #467

TRX fajlovi cuvaju vreme i rezultate, ali ne sadrze Git SHA. Navedene provere izvrsene su nad lokalnim izmenama koje su zatim commitovane kao `3339f434` odnosno `ea784514`. To su istorijski dokazi od 4.12.2026, a ne novi rezultati osnove `e56aafce`.

| Dokaz | Datum i vreme (Europe/Belgrade) | Obuhvat i veza sa kodom | Proslo / palo / preskoceno |
| --- | --- | --- | --- |
| D1 | 4.12.2026, 02:07 | Domen, servis, mutation audit i LAB-03 audit; izmene kasnije commitovane kao [`3339f434`](https://github.com/owlCoder/security-lab/commit/3339f434468623655c5eb717d97bead2a875accc) | 113 / 0 / 0 |
| D2 | 4.12.2026, 02:07 | AUD katalog, validator i LAB ugovor; ista priprema `3339f434` | 211 / 0 / 0 |
| D3 | 4.12.2026, 03:09 | Domen, servis i mutation audit posle ispravke rename ID-a; kasniji commit [`ea784514`](https://github.com/owlCoder/security-lab/commit/ea7845140684adb5fe8efdb679f9340258b14bed) | 101 / 0 / 0 |

Lokalni izvestaji: `TestResults/lab01-audit-review-lab.trx`, `lab01-audit-review-contract.trx` i `nikola-rename-after-fix.trx`. Pre ispravke dva nova rename slucaja namerno su pokazala problem (`nikola-rename-before-fix.trx`); posle ispravke oba prolaze u D3. Izvestaji su lokalni artefakti, a javni trag izmene i pregleda je PR #467, ukljucujuci [odobrenje Tima 12](https://github.com/owlCoder/security-lab/pull/467#pullrequestreview-6196518476).

Komande za ponovno pokretanje postojecih skupova iz korena repozitorijuma:

```powershell
dotnet test backend/Laboratories.Tests/Laboratories.Tests.csproj --configuration Release --filter "FullyQualifiedName~LaboratoryTests|FullyQualifiedName~LaboratoryServiceTests|FullyQualifiedName~LaboratoryMutationAuditTests|FullyQualifiedName~AuditLabAccessAuditTests" --logger "trx;LogFileName=lab01-visnja-lab.trx" --results-directory TestResults
dotnet test backend/Platform.Audit.Tests/Platform.Audit.Tests.csproj --configuration Release --filter "FullyQualifiedName~AuditDraftValidatorTests|FullyQualifiedName~AuditEventCatalogTests|FullyQualifiedName~LaboratoryAuditContractTests" --logger "trx;LogFileName=lab01-visnja-audit.trx" --results-directory TestResults
```

Ovi filteri odgovaraju klasama iz D1/D2; originalna komandna linija nije sacuvana u TRX-u. Pri novoj proveri zabeleziti stvarni `git rev-parse HEAD`, datum, rezultat i obuhvat; broj testova moze biti veci posle kasnijih dopuna drugih timova. Za ovu dokumentacionu dopunu testovi nisu ponovo izvrsavani.

### Upotreba AI alata (Visnja)

AI asistent je koriscen kao pomoc pri analizi postojeceg koda i ugovora, pripremi implementacije i testova, obradi review komentara i uredjivanju dokumentacije. Predlozi su proveravani kroz pregled razlika, postojece ugovore i evidentirana pokretanja testova. Ovo opisuje nacin koriscenja alata prema pravilima polaganja 10.1; rezultati i granice provera navedeni su zasebno.

## Povezani moduli i ogranicenja

| Modul | Veza i trenutno ogranicenje |
| --- | --- |
| IDN / Natasa | LAB-01 i LAB-07 citaju pravu sesiju (`SessionLabIdentityContext`, `LabCaller`). Fake identitet postoji samo u testovima. |
| ACC / LAB-03 | Prava nad kursom i resursom proverava server. `ICourseMembership` koristi memoriju u Development/Testing okruzenjima, a `AccCourseMembership` u ostalim host okruzenjima prihvata samo aktivno clanstvo. Podaci za izbor kursa na ekranu dodatno zavise od Team21 baze. |
| AUD (Tim 12) | Koristi se javni `IAuditWriter`; katalog je prosiren sa dva LAB dogadjaja, bez izmene starih pravila, context provider-a ili skladista. Baza Audit mora biti podesena da bi zapis zaista bio trajan. |
| Tim 20 / Gordana | Isti ugovor nad memorijom i PostgreSQL-om; konkurentne revizije i kontrolisani ponovni pokusaji su spojeni kroz PR #459, dokumentacija dopunjena kroz #534. Stari red bez kursa se obnavlja, ali LAB politike mu odbijaju pristup. |
| REV (Tim 4) | Objavljeni snapshot i zvanicni broj ostaju u REV-u. LAB brojac je odvojen interni dokaz trajnog ID-a; ne koristi se kao izvor lokalizovanog javnog sadrzaja. |
| AUT / Tim 11 | Nacrti i njihovo verzionisanje ostaju u Authoring-u. Ova izmena ne stvara drugi servis nacrta, ne menja njihove ugovore ni limite teksta. |
| LAB-02 i ostali LAB timovi | Metapodaci i preduslovi referenciraju trajni ID. Prilagodjene su samo postojece test-fixture fabrike novom domenskom Result povratnom tipu. |
| LAB-07 / Lana | Prevodi su u PostgreSQL-u (sema `lab_localization`, ista baza kao REV), a srpski tekst i evaluator u REV snapshot-u. Uspesno sacuvan prevod ima zapis `laboratory.translation.added` kroz `IAuditWriter`; odbijanje ostaje `access.denied`. Novi AUD tip ceka pregled Tima 12. |

Adapter citanja trenutno koristi nullable/list ugovor repozitorijuma: neispravan sacuvani red ne postaje vazeca laboratorija, vec se tretira kao odsutan/izostavljen. PostgreSQL adapter sada prijavljuje odbijen red tehnickim Error zapisom sa ID-em i kontrolisanim LaboratoryError kodom, bez teksta reda, sirovog statusa ili podataka autora. Sam povratni ugovor i dalje ne razlikuje ostecene podatke od nepostojeceg reda. Ovo ostaje ogranicenje koje treba resavati kroz zajednicki Result ugovor citanja, bez skrivenog sirenja trenutne promene na sve potrosace.

### Zavrsna demonstracija i otvorene integracije

Stanje na osnovi `e56aafce`, 5.12.2026; pregled koda i postojecih dokaza:

| Stavka | Trenutno stanje | Potreban zavrsni dokaz / odgovornost |
| --- | --- | --- |
| Prijava i LAB-01 tok iz ekrana | Prava sesija je povezana; README demo pokriva pripremljenu laboratoriju i preimenovanje. `LaboratoryDemoSeed` preskace PostgreSQL. | Natasa priprema pokretanje, kurs i clanove; Predrag i Marija proveravaju kreiranje -> citanje -> preimenovanje sa pravom sesijom i beleze datum/verziju. |
| Stvarni sr/en prikaz | `scripts/lab07/seed.ps1` (Lana, 5.12.2026) primenjuje REV, LAB-07 i LabVisibility migracije i upisuje objavljenu reviziju demo laboratorije, njen en prevod, nacrt bez prevoda, REV dozvole i objavljen zapis vidljivosti; seed je pokriven testom `LabLocalizationSeedTests`. | Marija proverava prikaz bez FAKE sadrzaja (isti `RevisionId` i evaluator, razlicit tekst) i belezi datum i verziju. |
| Dostupnost LAB-07 sadrzaja | Uradjeno: `LabContentReadPolicy` koristi isto pravilo kao LAB-03. Student vidi sadrzaj samo kada laboratorija nije arhivirana i kada je njen javni sadrzaj u LabVisibility potvrdjeno `Published`. Povucen (`Draft`/`Archived`), nepostojeci ili neispravan zapis vidljivosti daje isti 404 kao nepostojeca laboratorija, i kada REV ima objavljenu reviziju. `seed.ps1` upisuje objavljen zapis vidljivosti za demo laboratoriju. Testovi (pravi EF reader Tima 6 nad PostgreSQL-om): `ArchivedLaboratory_IsHiddenFromStudent_ButAuthorStillReadsIt`, `WithdrawnPublicContent_IsHiddenFromStudent_ButAuthorStillReadsIt`, `UnconfirmedVisibility_IsHiddenFromStudent_EvenWithPublishedRevision`, `PublishedPublicContent_KeepsContentVisibleToStudent`, `Seed_DemoLaboratoryIsPublishedInLabVisibility`. | REV objava jos ne upisuje LabVisibility zapis: dok se ne povezu, zapis vidljivosti se objavljuje kroz AUT-07 (ili seed za demo). |
| Audit prevoda | Uradjeno 5.12.2026: `laboratory.translation.added` posle upisa, akter iz sesije, kurs iz revizije, bez teksta; pozitivni i negativni HTTP testovi. | Tim 12 pregleda novi tip u AUD katalogu (`audit/CONTRACTS.md`). |
| Zajednicki LAB ID i objava | Dogovor je `LabId = Laboratory.Id` ([#405](https://github.com/owlCoder/security-lab/issues/405)). Na ovoj osnovi Authoring integracija iz [#531](https://github.com/owlCoder/security-lab/pull/531) / [#549](https://github.com/owlCoder/security-lab/pull/549) i REV -> LabVisibility objava jos nisu objedinjene. | Zajednicka REV/Authoring/LabVisibility integracija; dokumentovati stvarni demo put i preostali stub. Gocin interni brojac nije zamena za REV objavu. |

Ovo su odvojene obaveze: izmena zajednickog dokumenta ne dokazuje da je puna demonstracija izvrsena. Engleski prevodi su u PostgreSQL-u i ostaju posle restarta API-ja; seed se moze pokrenuti vise puta bez promene postojecih podataka.

## Testovi i pokretanje

Potreban je .NET SDK 10; Docker Desktop je potreban za izolovane PostgreSQL provere. Komande su iz korena repozitorijuma. Pokretanje aplikacije, demo korisnici i demo laboratorija su u README sekciji „LAB module – running and demo“; ovde su komande provere modula.

```powershell
dotnet build backend/SecurityLab.slnx --configuration Release
# Domen, servisi, HTTP i novi audit adapter; tri LAB-02 PostgreSQL slucaja zahtevaju zasebnu skriptu:
dotnet test backend/Laboratories.Tests/Laboratories.Tests.csproj --configuration Release --no-build --filter "TestCategory!=Integration"
# AUD katalog, validacija i writer bez testova koji zahtevaju posebno AUD runtime okruzenje:
dotnet test backend/Platform.Audit.Tests/Platform.Audit.Tests.csproj --configuration Release --no-build --filter "TestCategory!=AuditRuntime&TestCategory!=AuditPostgres"
# Gocini isti ugovorni testovi nad memorijom i zasebnim PostgreSQL kontejnerom:
dotnet test backend/Platform.Laboratories.IntegrationTests/Platform.Laboratories.IntegrationTests.csproj --configuration Release --no-build --filter "TestCategory=LAB-01"
# LAB-02 HTTP tok sa privremenom, izolovanom bazom; kontejner se potom uklanja:
./scripts/test-metadata-postgres.ps1 -NoBuild
```

`LaboratoryTests` proverava domenska pravila i nepromenljive podatke, `LaboratoryServiceTests` stvarne ishode slucajeva upotrebe, `LaboratoryMutationAuditTests` adapter i nedostupan writer, a `LaboratoryAuditContractTests` prihvatanje dogadjaja, zabranu sadrzaja i pouzdani akter/vreme/korelaciju. Lokalni test nije GitHub CI odobrenje niti demonstracija celog toka sa prijavom.
Pravu prijavu proveravaju `SessionIdentityAndAccessTests` (adapter sesije i podrazumevano odbijanje), `LaboratoriesSessionHttpTests` (HTTP sa kolacicem sesije i CSRF: 401 bez i sa nevazecom sesijom, `X-Test-User` bez sesije ne daje pristup, student 403, nastavnik kursa 201, blokiran nalog odbijen) i `LaboratoryDemoSeedTests` (demo podaci). Natasina README demonstracija je ranije rucno proverena u obuhvatu njenog odeljka; puna LAB-01/LAB-07 demonstracija i dalje ima gore navedene preduslove.

## Istorijske lokalne provere KT2 (3.12.2026)

3. decembra 2026. nakon uskladjivanja grane sa main osnovom `59483226` (ukljucujuci PR #432). Pre objavljivanja ukljucen je i `0b929f67` (PR #434, samo login/MFA frontend); provereni backend kod ostao je isti:

| Provera | Ishod |
| --- | --- |
| Build `SecurityLab.slnx`, Release | prosao, 0 gresaka; 17 postojecih upozorenja |
| Sira LAB regresija | 476 proslo; 3 LAB-02 PostgreSQL slucaja proverena zasebnom skriptom |
| AUD bez zasebnih `AuditRuntime` / `AuditPostgres` okruzenja | 483 proslo, bez preskakanja u izabranom skupu |
| Gocini ugovorni testovi: memorija i PostgreSQL | 28 proslo, bez preskakanja |
| Nova dijagnostika neispravnih sacuvanih redova | 9 proslo; ovaj skup je ukljucen i u siru LAB regresiju |
| Zasebna LAB-02 PostgreSQL skripta, ukljucujuci prethodno preskocena 3 slucaja | 7 proslo, bez preskakanja; privremeni kontejner uklonjen |

Izvestaji su u lokalnom `TestResults/` (`lab01-kt2-final-*.trx`; metadata izvestaj u `metadata-cd6b6e5836cd457a82d0a8b857278469/`). Ovo nisu novi rezultati osnove `e56aafce`, izvrsavanje svih testova celog projekta, PostgreSQL audit runtime provera ili potvrda celog HTTP toka sa pravom prijavom. Kasnije provere D1-D3, review i spojeni PR-ovi navedeni su u Visnjinom odeljku; Gocini noviji PostgreSQL rezultati su u njenom odeljku.

### Napomene uz sacuvane timske odeljke

Izbor "Bez test korisnika" pripada frontendu. LAB-01 server cita `X-Test-User` samo kad je u Development-u izricito ukljuceno `Laboratories:UseTestIdentity=true` (automatski testovi); aplikacija koristi pravu IDN sesiju (odeljak „Prijava i provera prava“).

Za Gocine ugovorne testove proverena NUnit/VSTest komanda je `--filter "TestCategory=LAB-01"`, kao u odeljku testova iznad. Gocin originalni tekst i novi dodatak iz PR-a #432 zadrzani su.

## LAB-07 backend: lokalizacija (Lana)

**Autor dela:** Lana Gojkovic / PR46/2023. Detaljan opis, DFD upisa i citanja i tabela pretnji: [LAB-07-localization.md](LAB-07-localization.md).

**Odgovornost:** `backend/Platform.LabLocalization` (domen, slucajevi upotrebe, PostgreSQL skladiste) i `backend/Platform.Api/Modules/LabLocalization` (HTTP, politike, adapteri ka REV-u, Access-u i Audit-u). Kriterijum LAB-07: obe jezicke varijante pokazuju istu reviziju i isti evaluator.

| Deo | Implementacija |
| --- | --- |
| Citanje `GET /api/laboratories/{id}/content?lang=sr\|en` | prvo pravo (`LabContentReadPolicy`), pa jezik, pa objavljena REV revizija; srpski tekst je tekst snapshot-a, en iz prevoda, bez prevoda povratak na srpski |
| Prevod `POST .../revisions/{revisionId}/translations` | samo autor laboratorije koji je nastavnik kursa (`LabTranslationPolicy`), samo `en`, samo za nacrt; drugi prevod istog jezika 409 |
| Skladiste | `PostgresLabLocalizationRepository`, sema `lab_localization`, tabela `translations`, PK `(revision_id, language)`, sopstvena EF migracija `CreateLabTranslations`; ista baza kao REV (`ConnectionStrings:Laboratories`). Bez nje: memorija samo u Development/Testing, inace 503 pri upisu |
| Audit | `AuditLocalizationAudit` pise `laboratory.translation.added` posle upisa (akter iz sesije, kurs iz revizije, resurs `Revision`, detalji `laboratoryId` i `language`); odbijanje je `access.denied` |
| Demo podaci | `scripts/lab07/seed.ps1` + `seed.sql`: objavljena revizija demo laboratorije `77777777-...`, en prevod, nacrt bez prevoda, REV dozvole, `Published` zapis u `lab_visibility`; idempotentno |

**Pretnje, kontrole, testovi i dokaz (LAB-07 backend, skraceno; puna tabela u LAB-07-localization.md):**

| Pretnja | Kontrola | Test | Dokaz |
| --- | --- | --- | --- |
| Jezik menja reviziju ili ocenjivanje | revizija i evaluator pre jezika; prevod nema evaluator | `SerbianAndEnglish_ShowTheSameRevisionAndEvaluator`, `Seed_SerbianAndEnglishShowTheSameRevisionAndEvaluator` | D4 |
| Student ili tudji nastavnik menja tekst | `LabTranslationPolicy` kroz `IAccessDecision`, pre citanja podataka | `StudentAddsTranslation_Returns403_StoresNothingAndIsAudited`, `TeacherWhoIsNotAuthorOrMember_CannotAddTranslation` | D4 |
| Objavljen tekst se menja mimo REV pregleda | prevod samo za nacrt (409 `REVISION_NOT_DRAFT`); provera nacrta i upis u istoj transakciji pod `FOR SHARE` na redu revizije, pa objava i prevod ne mogu da se preteknu | `PublishedRevision_CannotBeTranslated_Returns409`, `TranslationRacingPublication_NeverLandsOnAPublishedRevision` | D4 |
| Gubitak prevoda posle restarta | PostgreSQL skladiste, bez tihog pada u memoriju van Development-a | `Translation_SurvivesApiRestart`, `Translation_IsStoredInPostgreSql` | D4 |
| Privilegovana izmena bez traga ili sa podmetnutim akterom | audit posle upisa, akter iz sesije, bez teksta | `AddedTranslation_IsAuditedWithTrustedActorAndWithoutText`, `RefusedOrConflictingTranslation_IsNotAuditedAsSuccess` | D4 |

D4: 5.12.2026, osnova `8998b9fe` sa ovom dopunom, lokalno (Linux, Docker, `postgres:17-alpine`): build bez gresaka, LAB-07 unit 60/60, LAB-07 integracioni 34/34, AUD 769/769. Nije GitHub CI provera.

```powershell
dotnet test backend/Platform.LabLocalization.Tests/Platform.LabLocalization.Tests.csproj -c Release
dotnet test backend/Platform.Laboratories.IntegrationTests/Platform.Laboratories.IntegrationTests.csproj -c Release --filter "TestCategory=LAB-07"
powershell -ExecutionPolicy Bypass -File scripts/lab07/seed.ps1
```

**Upotreba AI alata (Lana):** AI asistent (Claude) mi je pomagao pri analizi postojecih ugovora (REV, Access, Audit, seed Tima 10), pri izradi PostgreSQL skladista, audit adaptera, seed skripte i testova i pri uredjivanju dokumentacije. Izmene sam pregledala, uskladila sa postojecim ugovorima i proverila build-om i testovima (D4).

## Frontend i pristupacnost (LAB-07, stanje KT2)

**Autor dela:** Marija Krsmanovic / PR 45/2023 (GitHub: marijjak). Starija KT1 verzija: `LAB-07-frontend.md`.

**Odgovornost:** ekran laboratorija u `frontend/src/components/labs/` i pozivi ka serveru u `frontend/src/api/`. Frontend samo pomaze korisniku; prava i validaciju proverava server. Frontend nije bezbednosna granica.

| Panel | Ruta na serveru | Identitet | Stanje |
| --- | --- | --- | --- |
| Nova laboratorija (`CreateLabForm`, izbor kursa radi LAB-02) | `POST /api/laboratories/` | prava sesija (kolacic); `X-Test-User` samo ako je u razvoju izabran test korisnik | uradjeno |
| Promena naslova (`RenameLabForm`) | `PATCH /api/laboratories/{id}/title` | isto kao kreiranje | uradjeno |
| Prikaz po jeziku (`LabView`) | `GET /api/laboratories/{id}/content?lang=sr\|en` | prava sesija (kolacic), bez `X-Test-User` | uradjeno |
| Engleski prevod (`TranslationForm`) | `POST /api/laboratories/{id}/revisions/{revisionId}/translations` | prava sesija | uradjeno |
| Pretraga (`LabSearch`, LAB-05 tim) | `GET /api/laboratories/search` | kao LAB-01 | nije deo ovog zadatka |

**Kako je kod podeljen (jedna odgovornost po delu):**

- `api/labs.ts`: LAB-01 pozivi (`createLab`, `renameLab`), citanje LAB-07 sadrzaja (`getLabContent`) i prevod odgovora u ishod (`toFailure`). Ne baca izuzetke: svaka greska postaje vrednost (`invalid`, `unauthenticated`, `forbidden`, `notFound`...), isto kao Result obrazac na serveru.
- `api/labTranslations.ts`: samo dodavanje prevoda (`addTranslation`), sa posebnim ishodom `notDraft` za 409 `REVISION_NOT_DRAFT`.
- Komponente ne zovu `fetch` direktno; svaka forma radi jednu stvar. `messages.ts` je jedino mesto gde se ishod pretvara u poruku, `ResultMessage` jedino mesto gde se poruka prikazuje, `SignInPrompt` vodi na postojeci login ekran (IDN).
- Lazni sadrzaj (`fakeLabContent.ts`) se ukljucuje samo izricito (`VITE_LAB07_FAKE_CONTENT=true`) i u testovima glumi server.

```mermaid
flowchart LR
  subgraph FE["frontend/src (React)"]
    SEC["LabsSection<br/>samo slaze panele"]
    SEC --> CF["CreateLabForm"]
    SEC --> RF["RenameLabForm"]
    SEC --> LV["LabView<br/>sr/en"]
    SEC --> TF["TranslationForm"]
    SEC -.-> TU["TestUserPicker<br/>(FAKE, samo DEV, opciono;<br/>podrazumevano prava prijava)"]
    CF --> MSG["messages.ts + ResultMessage<br/>+ SignInPrompt"]
    RF --> MSG
    LV --> MSG
    TF --> MSG
    CF --> L["api/labs.ts"]
    RF --> L
    LV --> L
    TF --> T["api/labTranslations.ts"]
    T --> L
    L --> CS["auth/csrf.ts (US-15)"]
    T --> CS
  end
  L -->|"POST /, PATCH /{id}/title"| LAB01["LaboratoriesEndpoints<br/>LAB-01"]
  L -->|"GET /{id}/content?lang"| LOC["LabLocalizationEndpoints<br/>LAB-07"]
  T -->|"POST /{id}/revisions/{rev}/translations"| LOC
  LOC --> REV[("Objavljene revizije<br/>REV")]
  TU -.->|"X-Test-User samo kad server u razvoju<br/>izricito ukljuci test identitet"| LAB01
```

```mermaid
flowchart LR
  U["Nastavnik / student"] -->|"ID, naslov, jezik, prevod"| P1
  subgraph B["Browser - nepouzdana zona"]
    P1(("1 Unos i pomocna provera<br/>(samo pomoc)")) --> P2(("2 API sloj<br/>kolacic sesije + CSRF"))
    P5(("5 Prikaz kao TEKST<br/>bez HTML-a"))
  end
  P2 -->|"zahtev"| G
  subgraph S["Server - granica poverenja"]
    G(("3 Sesija i pravo<br/>401 / 403 / 404")) -->|"dozvoljeno"| V(("4 Validacija i slucaj upotrebe<br/>400 / 409"))
    V --> D[("Laboratorije, revizije, prevodi")]
  end
  G -->|"401, 403, 404"| P5
  V -->|"200 / 201 ili 400 / 409"| P5
  P5 -->|"poruka ili sadrzaj"| U
```

**Bezbednost i pristupacnost:**

- Sav tekst sa servera (naslov, opis, uputstvo, prevod) prikazuje se kao tekst; nigde nema `dangerouslySetInnerHTML` (SEC-05).
- Poruke o greskama su nase i fiksne: prevode se samo poznati kodovi (`INVALID_TITLE`, `INVALID_COURSE`, `INVALID_BODY`, `INVALID_LANGUAGE`...), tekst sa servera se ne prikazuje (OPS-07). Tudja i nepostojeca laboratorija daju istu poruku, kao i na serveru.
- LAB-07 pozivi ne salju `X-Test-User`; nose samo kolacic sesije. Izmene idu kroz `csrfFetch` (US-15).
- Klijent ne salje ID laboratorije, autora ni status; pri prevodu salje samo `en`, jer je srpski tekst deo revizije.
- Svako polje ima `label`, opisi su vezani preko `aria-describedby`, neispravno polje dobija `aria-invalid`, uspeh je `role="status"`, greska `role="alert"`, engleska polja i prikazan tekst imaju `lang`. Sve radi tastaturom (Tab, strelice, Enter), bez `tabindex` vecih od 0; fokus ima vidljiv okvir; kontrast je iznad 4.5:1.

**Negativni scenariji i testovi** (`frontend/src/components/labs/`):

| Scenario | Ocekivano | Test |
| --- | --- | --- |
| Naslov `<script>alert(1)</script>` | prikazan kao tekst, nista se ne izvrsava | `LabView.test.tsx` (SEC-05) |
| Bez prijave | 401, poruka i link na prijavu, bez sadrzaja | `LabView`, `RenameLabForm`, `TranslationForm` testovi |
| Tudja ili nepostojeca laboratorija | ista poruka 404 | `LabView.test.tsx`, `RenameLabForm.test.tsx` |
| Student menja naslov ili dodaje prevod | 403 sa servera | `RenameLabForm.test.tsx`, `TranslationForm.test.tsx` |
| Neispravan naslov, kurs, telo ili jezik | 400 sa nasom porukom, polje oznaceno | `labsApi.test.ts`, forme |
| Prevod objavljenoj reviziji | 409, jasna poruka | `labTranslationsApi.test.ts`, `TranslationForm.test.tsx` |
| LAB-07 zahtev | ide na `/content`, bez `X-Test-User` | `labsApi.test.ts`, `LabView.test.tsx` |
| Kreiranje i promena naslova bez test korisnika | samo kolacic sesije, bez `X-Test-User` | `labsApi.test.ts` |
| Prazna polja | nista se ne salje serveru | forme |

**Pretnje, kontrole, testovi i dokaz** (specifikacija 7.1: tabela pretnja–kontrola–test–dokaz za frontend deo modula):

| Pretnja | Kontrola | Test | Dokaz |
| --- | --- | --- | --- |
| Ubacivanje skripte kroz naslov, opis ili prevod (XSS) | sav tekst se prikazuje kao tekst, nigde `dangerouslySetInnerHTML` | `LabView.test.tsx`: "SEC-05: naslov `<script>alert(1)</script>` prikazuje se kao običan tekst i ne izvršava se" | test prolazi; rucno 4.12.2026, FAKE primer sa HTML-om prikazan kao tekst |
| Student menja naslov, pravi laboratoriju ili dodaje prevod preko ekrana | odluku donosi server (403/404), frontend samo prikazuje odgovor | `RenameLabForm.test.tsx`: "student: 403 sa servera"; `CreateLabForm.test.tsx`: "student: server vraća 403 i forma prikazuje zabranu"; `TranslationForm.test.tsx`: "student: 403 sa servera, ništa se ne dodaje" | testovi prolaze; rucno 4.12.2026, student@example.com dobio 404 pri promeni naslova |
| Neprijavljen korisnik cita sadrzaj laboratorije | zahtev nosi samo kolacic sesije; na 401 nema sadrzaja, samo poruka i link na prijavu | `LabView.test.tsx`: "bez prijave: poruka 401, link na prijavu, bez sadržaja" | test prolazi; rucno 4.12.2026, poruka i link bez prijave |
| Klijent podmece svoj ID, autora ili status | telo zahteva nosi samo naslov (i kurs pri kreiranju); ID dodeljuje server | `labsApi.test.ts`: "šalje samo naslov, bez ID-ja, na serversku putanju" | test prolazi; rucno 4.12.2026, ID ostao isti posle promene naslova |
| Lazni identitet sa klijenta (`X-Test-User`) | LAB-07 pozivi ga ne salju; server ga prihvata samo u automatskim testovima | `LabView.test.tsx`: "ne šalje test identitet: LAB-07 prima samo pravu sesiju" | test prolazi |
| Poruka o gresci otkriva interne detalje servera | prikazuju se samo nase fiksne poruke za poznate kodove | `labsApi.test.ts`: "400 ne prikazuje proizvoljan tekst sa servera" | test prolazi |
| Izbor jezika menja reviziju ili ocenjivanje | prikazuju se `revisionId` i evaluator koje vrati server | `labsApi.test.ts`: "sr i en imaju istu reviziju i isti evaluator, a različit tekst" | test prolazi; rucno 4.12.2026, ista revizija i evaluator na sr i en |

Svi testovi se pokrecu sa `npm test` u `frontend/` (na `main` grani 4.12.2026: 801 prolazi); CI na `main` je zelen.

**Pokretanje i provera:**

```powershell
cd frontend
npm ci
npm test
npm run build
npm run dev   # http://localhost:5173, sekcija "Laboratorije i jezicke verzije"
```

Prikaz po jeziku i prevod traze prijavu na `/login` (IDN) i backend sa bazom; prikazuje se samo objavljena revizija, pa za demonstraciju treba laboratorija sa objavljenom revizijom (demo podaci: prijava i demo, Natasa). Bez servera (FAKE rezim):

- Bash: `VITE_LAB07_FAKE_CONTENT=true npm run dev`
- PowerShell (Windows): `$env:VITE_LAB07_FAKE_CONTENT="true"; npm run dev`
- ili fajl `frontend/.env.development.local` sa redom `VITE_LAB07_FAKE_CONTENT=true` (git ga ignorise; `false` ili brisanje fajla vraca pravi server).

**Prava prijava:** svi LAB pozivi iz frontenda nose kolacic sesije (`credentials: 'same-origin'`). Podrazumevano ("Bez test korisnika") se `X-Test-User` ne salje, pa kreiranje i promena naslova rade sa pravom IDN sesijom, koju LAB-01 server cita od PR #468 (prijava i provera prava). `TestUserPicker` ostaje samo kao pomocni alat za razvoj: zaglavlje koje salje server uzima u obzir samo kad je test identitet u razvoju izricito ukljucen. Test `labsApi.test.ts` ("prava prijava, bez test korisnika") proverava da kreiranje i promena naslova tada nose samo kolacic.

**Demo scenario za frontend** (nalozi i demo laboratorija iz README sekcije „LAB module – running and demo“, sekcija „Laboratorije i jezicke verzije“ na `http://localhost:5173`):

1. Bez prijave, u „Prikaz laboratorije“ unesite bilo koji ID: poruka „Niste prijavljeni…“ i link „Prijavite se“ (401), sadrzaj se ne prikazuje.
2. Prijava kao `teacher@example.com`, „Promena naslova“ sa ID-em `77777777-7777-7777-7777-777777777777`: poruka da je naslov promenjen, ID ostaje isti.
3. Prijava kao `student@example.com`, ista promena: „Laboratorija ne postoji ili nemate pristup.“, bez otkrivanja da laboratorija postoji.
4. Prikaz po jeziku i XSS bez REV baze, u FAKE rezimu (`$env:VITE_LAB07_FAKE_CONTENT="true"; npm run dev`, test korisnik nije potreban):
   - „Primer: veb server (sr i en)“, pa prebacivanje Srpski / English: menja se samo tekst, revizija i evaluator ostaju isti;
   - „Primer: tekst sa HTML-om (samo sr)“: `<script>` i HTML se vide kao obican tekst; na English se prikazuje napomena da prevod ne postoji i srpski tekst.
5. Sve se prolazi tastaturom: Tab kroz polja, strelice za jezik, Enter za slanje.

**Preostala ogranicenja i zavisnosti (stanje 4.12.2026):**

- Kreiranje iz ekrana zavisi od liste kurseva iz ACC-01 (Tim 21). Bez njihove baze (`ConnectionStrings__Team21`) forma prikazuje „Nije moguće učitati kurseve“ i laboratorija ne moze da se napravi iz ekrana; promena naslova radi na demo laboratoriji.
- Prikaz sr/en na pravom serveru trazi REV bazu sa objavljenom revizijom (`ConnectionStrings__Laboratories` i REV migracije). Od 5.12.2026 te podatke priprema `scripts/lab07/seed.ps1` (LAB-07 backend); bez njih se sr/en i XSS demonstriraju u FAKE rezimu, a isti prikaz je pokriven testovima sa laznim serverom.
- Engleski prevodi se na serveru cuvaju u PostgreSQL-u (od 5.12.2026) i ostaju posle restarta API-ja.
- Frontend ne odlucuje o pravima: kad se ove zavisnosti povezu, ekran se ne menja, jer poziva iste rute.

**Upotreba AI alata:** AI asistent (Claude) mi je pomagao pri izradi frontend dela (komponente, API klijent, testovi) i pri proveri uskladjenosti sa `main` granom i radom ostalih timova. Sve izmene sam pregledala, pokrenula testove i build i rucno proverila tok u pretrazivacu pre slanja.


## KT2: Skladiste i PostgreSQL (LAB-01, Gordana)

Detaljan opis: [LAB-01-storage.md](LAB-01-storage.md).

- **Ugovor:** `ILaboratoryRepository` je jedini ulaz u skladiste. Greske se ne bacaju kao izuzeci, nego se vraca `RepositoryResult` sa statusom `Ok`, `NotFound`, `DuplicateId`, `InvalidInput` ili `Unavailable` (skladiste nije podeseno).
- **Dve implementacije:** `InMemoryLaboratoryRepository` (memorija) i `PostgresLaboratoryRepository` (adapter Tima 20, tabele `authoring.laboratories` i `authoring.lab_revisions`).
- **Testovi ugovora:** isti skup od 14 testova (`backend/Platform.Laboratories.IntegrationTests/Lab01Storage/`) prolazi nad obe implementacije, ukljucujuci kriterijum LAB-01: ID ostaje isti kroz revizije i promenu naslova. PostgreSQL deo radi nad privremenom bazom u Docker-u (Testcontainers); u CI-ju se izvrsava u proveri "REV-05 domain and persistence". Tim 20 je u isti PostgreSQL deo dodao testove istovremenih revizija i ponovnih pokusaja (#459).
- **Revizije i REV (Tim 4):** zvanicni broj revizije daje REV pri objavi; LAB-01 brojac je interni dokaz trajnog ID-a. Oba koriste isti `LaboratoryId`, bez izmene koda u bilo kom modulu.

Pokretanje (potreban pokrenut Docker Desktop):

```powershell
dotnet test backend/Platform.Laboratories.IntegrationTests/Platform.Laboratories.IntegrationTests.csproj --filter "TestCategory=LAB-01"
```

### Arhitektura skladista sa PostgreSQL-om

Puna strelica: postojeca veza u kodu. Isprekidana: koristi se samo u testovima.

```mermaid
flowchart LR
  SVC["LaboratoryService (LAB-01 API)"] --> REPO[["ILaboratoryRepository"]]
  REPO --> MEM["InMemoryLaboratoryRepository"]
  REPO --> PGR["PostgresLaboratoryRepository (Tim 20)"]
  PGR --> STORE["PostgresLaboratoryStore"]
  STORE --> CTX["LaboratoryDbContext (migracije Tima 20)"]
  CTX --> DB[("PostgreSQL, sema authoring: laboratories, lab_revisions")]
  CONTRACT["Testovi ugovora (Lab01Storage)"] -.-> MEM
  CONTRACT -.-> PGR
  CONTRACT -.->|"privremena baza (Testcontainers)"| DB
```

Koja implementacija radi u aplikaciji bira se konfiguracijom: sa `ConnectionStrings:Authoring` koristi se PostgreSQL, bez nje u Development okruzenju memorija, a van Development-a `UnavailableLaboratoryRepository` (bez tihog upisa u memoriju).

### DFD skladista sa granicom poverenja

```mermaid
flowchart LR
  C["Klijent (nepouzdana zona)"] -->|"HTTP zahtev"| P1
  subgraph S["Server: granica poverenja"]
    P1["1. Identitet i provera prava"] -->|"odbijeno"| X["401 / 403, skladiste se ne poziva"]
    P1 -->|"dozvoljeno"| P2["2. LaboratoryService"]
    P2 -->|"laboratorija, izmena, nova revizija"| P3["3. ILaboratoryRepository"]
    P3 -->|"SQL preko EF Core, parametri"| D1[("authoring.laboratories")]
    P3 -->|"sledeci broj u transakciji"| D2[("authoring.lab_revisions")]
    D1 -->|"red po ID-u"| P3
    D2 -->|"revizije po broju"| P3
    P3 -->|"RepositoryResult: Ok / NotFound / DuplicateId / InvalidInput / Unavailable"| P2
  end
  P2 -->|"odgovor bez internih detalja baze"| C
  X --> C
```

Klijent nikad ne bira ID laboratorije ni broj revizije; oba dodeljuje server. Lozinka baze je samo u lokalnom `.env` / konfiguraciji, nikad u Git-u. Baza slusa samo na `127.0.0.1`.

### Pokretanje sa bazom (docker compose)

Za testove ugovora nista od ovoga nije potrebno: oni sami podizu i brisu privremenu bazu. Za rucno pokretanje aplikacije sa PostgreSQL skladistem:

```powershell
# 1) lokalna konfiguracija (ne ide u Git); zameniti CHANGE_ME vrednosti
copy .env.example .env

# 2) podici bazu i proveriti da je zdrava
docker compose up -d db
docker compose ps

# 3) API koristi PostgreSQL skladiste kada postoji connection string (vrednosti iz .env)
$env:ConnectionStrings__Authoring = "Host=127.0.0.1;Port=5432;Database=<POSTGRES_DB>;Username=<POSTGRES_USER>;Password=<POSTGRES_PASSWORD>"

# 4) zaustavljanje (dodati -v za brisanje podataka)
docker compose down
```

Semu `authoring` kreiraju migracije `LaboratoryDbContext` (Tim 20, `Platform.LaboratoryPersistence`). Testovi ugovora ih primenjuju sami nad privremenom bazom.


**Istovremene revizije u PostgreSQL-u:** PostgresLaboratoryStore ponavlja celu Serializable transakciju kod konflikata 40001 i odgovarajuceg 23505. Svaki pokusaj ponovo cita poslednji broj revizije. Nakon najvise 20 pokusaja vraca se kontrolisani neuspeh (RepositoryResult.Unavailable), bez novog izuzetka za ocekivani konflikt. Integracioni test ConcurrentRevisions_TenRequests_CreateNumbersOneToTen potvrdio je uspesno kreiranje revizija 1-10. Cela LAB-01 grupa prosla je tada sa 29/29 testova (rezultat Tima 20 iz #459); posle dodatnih testova ponovnih pokusaja trenutno je 33/33.

### Pretnje, kontrole, testovi i dokaz (skladiste)

Specifikacija 7.1: tabela pretnja–kontrola–test–dokaz za skladiste laboratorija i revizija. Detaljnije u [LAB-01-storage.md](LAB-01-storage.md).

| Pretnja | Kontrola | Test | Dokaz |
| --- | --- | --- | --- |
| Postojeca laboratorija se pregazi novom sa istim ID-em | u memoriji `TryAdd`, u PostgreSQL-u primarni kljuc; vraca se `DuplicateId`, original ostaje | `Add_WithExistingId_ReturnsDuplicateIdAndKeepsOriginal` (jedinicni i ugovor) | test prolazi nad memorijom i PostgreSQL-om |
| Izmena promeni ID, kurs, autora ili vreme kreiranja | izmena menja samo naslov i status; ID ostaje isti kroz revizije | `RevisionsAndRename_KeepTheSameLaboratoryId`, `Rename_KeepsIdAndChangesOnlyTitle` | testovi prolaze nad memorijom i PostgreSQL-om |
| Nesacuvana izmena objekta zavrsi u skladistu | cuva se kopija podataka; citanje vraca novu instancu kroz `Laboratory.Rehydrate` | `ChangeWithoutUpdate_IsNotStored` | test prolazi |
| Dve istovremene revizije dobiju isti broj | memorija: `lock`; PostgreSQL: Serializable transakcija, jedinstveni indeks i do 20 ponovljenih pokusaja (Tim 20, #459) | `ConcurrentRevisions_GetUniqueConsecutiveNumbers` (memorija), `ConcurrentRevisions_TenRequests_CreateNumbersOneToTen` (PostgreSQL, Tim 20) | testovi prolaze; brojevi bez duplikata i rupa |
| Revizija za nepostojecu laboratoriju | `NotFound`, nista se ne upisuje | `AddRevision_ForMissingLaboratory_ReturnsNotFound` | test prolazi |
| Neispravan ulaz srusi zahtev | `InvalidInput` i `LabRevisionResult` sa razlogom, bez izuzetaka | `Add_WithNull_ReturnsInvalidInput`, `Create_WithNumberBelowOne_IsRejected` | testovi prolaze |
| Bez baze van Development-a podaci se tiho cuvaju u memoriji i nestanu | `UnavailableLaboratoryRepository` (fail closed): upis vraca `Unavailable`, citanje ne nalazi nista | `UnavailableLaboratoryRepositoryTests` (5 testova) | testovi prolaze |
| Lozinka baze dospe u Git | samo lokalni `.env` (u `.gitignore`); testna baza ima nasumicnu lozinku | pregled `.gitignore` i `PostgresLaboratoryRepositoryContractTests` | `.env` i `.env.*` su u `.gitignore` |

**Upotreba AI alata:** AI asistent mi je pomagao da razumem postojeci kod i ugovore drugih timova (adapter Tima 20, REV), da pripremim testove ugovora i dokumentaciju i da proverim uskladjenost sa `main` granom. Sve izmene sam pregledala, pokrenula testove lokalno i proverila da mogu da objasnim svaki deo koda.

### Brzo pokretanje (LAB-01 skladiste)

Sve komande se pokrecu iz korena repozitorijuma (`security-lab`).

Jedinicni testovi skladista, revizije i `Unavailable` (bez baze, bez Docker-a):

```powershell
dotnet test backend/Laboratories.Tests/Laboratories.Tests.csproj --filter "FullyQualifiedName~LaboratoryRepositoryTests|FullyQualifiedName~UnavailableLaboratoryRepositoryTests|FullyQualifiedName~LabRevisionTests"
```

Testovi ugovora nad memorijom i PostgreSQL-om (potreban pokrenut Docker Desktop):

```powershell
dotnet test backend/Platform.Laboratories.IntegrationTests/Platform.Laboratories.IntegrationTests.csproj --filter "TestCategory=LAB-01"
```

Rucno pokretanje baze u Docker-u (u `.env` prvo zameniti `CHANGE_ME` vrednosti):

```powershell
copy .env.example .env
docker compose up -d db
docker compose ps
```

Gasenje baze:

```powershell
docker compose down
```
