# REV-05 — slučajevi upotrebe i API

**Autor:** Marko, Tim 4. **Zahtevi:** REV-05, uz REV-01, REV-02 i SEC-01/SEC-08.

API pokriva predaju revizije, pregled, vraćanje na doradu i odobrenje. Odobrenje odmah objavljuje reviziju, u skladu sa postojećim prelazom u Matijinom domenu i očekivanjem frontenda. Aplikacija čita autora i kurs iz revizije i identitet pozivaoca iz serverskog resolvera.

## Arhitektura

```mermaid
flowchart LR
    UI["Frontend — autor i pregledavač"] -->|"HTTPS /api/revisions"| HTTP["ReviewEndpoints — validacija HTTP zahteva"]
    HTTP --> ID["IRequestSubjectResolver — identitet i stanje naloga"]
    HTTP --> UC["ReviewService — tok, autorizacija i transakcija"]
    HTTP --> DR["DraftRevisionService — kreiranje nacrta i hash"]
    DR --> ACC
    DR --> CTX
    UC --> ACC["IAccessDecision — dozvola za konkretnu reviziju"]
    UC --> SRC["IPublicationSource — REV-01 snapshot i REV-02 validacija"]
    UC --> DOMAIN["LabRevision i CoursePublishPolicy — pravila prelaza"]
    UC --> CTX["LaboratoriesDbContext — stanje, istorija, potvrda zahteva"]
    CTX --> PG[("PostgreSQL / laboratories")]
    ACC -.-> AUD["IAccessAuditWriter — audit pristupnih odluka"]
```

## Tok podataka (DFD)

```mermaid
flowchart LR
    subgraph C["Klijent — nepouzdana strana"]
        A["Autor"]
        R["Pregledavač"]
    end
    subgraph S["Serverska granica poverenja"]
        P1(["1. Učitaj identitet i proveri pristup"])
        P2(["2. Učitaj listu ili detalj"])
        P3(["3. Proveri stanje, verziju, hash i ključ"])
        P4(["4. Ponovo validiraj snapshot i dodeli broj"])
        P5(["5. Upiši ili vrati potvrđeni rezultat"])
        P6(["6. Kreiraj nacrt i izračunaj hash"])
        V["Adapter sadržaja i evaluator validator"]
        X["Audit pristupnih odluka"]
    end
    subgraph DB["Granica skladišta — PostgreSQL"]
        D1[("D1 Revizije i politike kursa")]
        D2[("D2 Odluke i operacije, brojevi i snapshot-i")]
        D3[("D3 Definicije revizija")]
        D4[("D4 LAB skladište — laboratorija i stvarni kurs")]
    end
    A -->|"Predaja / pregled: ID, verzija, hash, ključ"| P1
    A -->|"Kreiranje: laboratorija, kurs, definicija"| P1
    R -->|"Lista / odluka: ID, verzija, hash, ključ, komentar"| P1
    P1 -->|"Autorizovani identitet i opseg"| P2
    P1 -->|"Autorizovana komanda"| P3
    P1 -->|"Dozvola kursa i vlasništvo laboratorije"| P6
    D4 -->|"Pouzdani CourseId i CreatedBy; nepoznata veza se odbija"| P6
    P6 -->|"Nova revizija"| D1
    P6 -->|"Definicija"| D3
    P6 -->|"ID, verzija i hash"| A
    P1 -.->|"Odluka pristupa i korelacija"| X
    D1 -->|"Metapodaci i politika"| P2
    D2 -->|"Istorija bez snapshot-a"| P2
    D1 -->|"Stanje pod zaključavanjem"| P3
    D2 -->|"Prethodna potvrda"| P3
    P3 -->|"Novo odobrenje"| P4
    P4 <-->|"ID / validirani bajtovi ili greške"| V
    D3 -->|"Sačuvana definicija"| V
    P3 -->|"Predaja, vraćanje ili ponavljanje"| P5
    P4 -->|"Validirani snapshot i broj"| P5
    P5 -->|"Status i verzija"| D1
    P5 -->|"Odluka, potvrda, snapshot pri objavi"| D2
    P2 -->|"Lista ili detalj"| C
    P5 -->|"Rezultat ili šifra greške"| C
```

## HTTP ugovor

- `GET /api/revisions/pending-reviews?courseId=<guid>` vraća samo autorizovane revizije na pregledu. Filter kursa je opcioni i ne dodeljuje pristup.
- `GET /api/revisions/mine` i `GET /api/revisions/{id}` podržavaju postojeći prikaz liste i detalja. Bez dozvole za detalj vraća se `404`.
- `POST /api/revisions/{id}/submit|approve|return` koristi `Idempotency-Key` (1–128 ASCII slova, cifara, crtica ili donjih crta), `rowVersion` kao decimalni string i `contentHash` kao 64 mala heksadecimalna znaka. `return` zahteva komentar do 1000 znakova nakon trimovanja. `approve` prima opciono obrazloženje do 1000 znakova; prazan ili samo razmaci se čuva kao da komentara nema. `submit` ne prima komentar.
- `409 revision_changed` označava zastarelu verziju ili drugi hash. `409 idempotency_key_reused` označava ponavljanje ključa sa promenjenim zahtevom. `422 validation_failed` vraća greške validatora. `503 publication_unavailable` označava da nema pouzdanog sadržaja za objavu.
- Autor revizije i akter svake odluke u istoriji prikazuju se e-mailom naloga iz Identity modula (`IAccountEmailReader`, jedan upit po zahtevu). Ako nalog ne postoji, `displayName` ostaje ID naloga. Ako čitanje iz Identity modula ne uspe (npr. baza nije dostupna), `PersistenceOperation.RunAsync` vraća `Failure`, servis upisuje upozorenje u log bez detalja greške i prikazuje ID-jeve; čitanje revizije i liste ne pada sa `500`, jer prikaz imena nije bezbednosno kritičan.
- REV-05 API modul (`ReviewService`, `DraftRevisionService`, `StoredPublicationSource`, `PublicationDefinition`) koristi Result Pattern iz `PersistenceOperation` (#323, #332) i nema eksplicitno hvatanje ni bacanje izuzetaka:
  - Neuspešan upis odluke ili potvrda transakcije daje `500 storage_failure`. Ako je revizija u međuvremenu dobila drugu verziju (sveže čitanje posle neuspeha), odgovor je `409 revision_changed`. Pre potvrde transakcije sve se pri izlasku poništava.
  - Nedostupno skladište laboratorija pri pravljenju nacrta daje `503 laboratory_unavailable` bez upisa.
  - Oštećena sačuvana definicija nema pregled u detalju, a odobrenje vraća `422 validation_failed`.
  - Svaki javni ulaz (`ApplyAsync`, `GetAsync`, `ListAsync`, `CreateAsync`) ide kroz `ReviewService.Guarded`: neuspeh bilo gde u zahtevu (kontekst, zaključavanje, čitanje, Access, Audit) vraća `500 storage_failure` i upozorenje u log sa `CorrelationId`, bez detalja greške; otkazan zahtev vraća `499 request_canceled`. Nijedan izuzetak ne izlazi iz modula (odeljak 5.2 Pravila polaganja). Otvorena transakcija se poništava pri izlasku samo ako do potvrde (commit) nije došlo.
  - Posle uspešne potvrde odluka i Audit zapis su trajno sačuvani, a servis još priprema odgovor (`Detail`: čitanje istorije, politike, definicije i provera dozvola). Ako to ne uspe, klijent dobija `500 storage_failure` iako je odluka sačuvana. Klijent tada ponavlja zahtev sa **istim** `Idempotency-Key`: servis pronalazi sačuvanu operaciju i vraća `200` sa istim ishodom, bez druge odluke i bez novog Audit zapisa. Novi ključ bi dobio `409 revision_changed`, jer je verzija revizije već promenjena.
  - `StoredPublicationSource` pri nedostupnoj bazi ne vraća kandidata, pa odobrenje odgovara sa `503 publication_unavailable`.
- Upotreba AI alata za ovaj deo opisana je u [`REV-05-AI-USAGE.md`](REV-05-AI-USAGE.md).
- Ponovljeni uspešan zahtev istog aktera za istu reviziju vraća stanje i istoriju do originalne operacije, uz trenutno izračunate dozvole. Provera pristupa važi i pri ponavljanju. Ključ, verzija, odluka, komentar i rezultat ostaju upisani posle restarta.

`FOR UPDATE` zaključava red revizije, `FOR SHARE` štiti politiku tokom odluke, a EF proverava `RowVersion`. Pri objavi se SHA-256 računa nad kopijom tačnih validiranih bajtova. Zaključavanje po ID-u laboratorije i jedinstveni indeks sprečavaju dodelu istog broja dvema objavama. Brojevi počinju od 1 u ovom skladištu. U slučaju zajedničkog REV-01 skladišta treba usaglasiti jedan izvor brojeva. Transakcija upisuje stanje, odluku i potvrdu zajedno.

## Integracija i konfiguracija

- Podesiti `ConnectionStrings__Laboratories` i primeniti migraciju `AddReviewOperations` kroz postojeći `LaboratoriesDbContext`. Migracija dodaje tabelu; stare odluke ostaju u Matijinoj tabeli, a novi prikaz istorije koristi zapise ovog toka.
- Sve rute za revizije zahtevaju aktivan nalog kroz centralni middleware i radnju `revision.entry`. Servis zasebno proverava dozvolu nad konkretnim resursom. Luka treba da registruje `revision.read`, `revision.mine`, `revision.pending.reviews`, `revision.submit`, `revision.approve` i `revision.return` nad resursom tipa `revision` sa GUID-om revizije. Politike treba da provere pristup kursu iz pouzdanog izvora. Mutacije traže dozvolu i za čitanje detalja. Produkcija zahteva usklađivanje centralnog izvora identiteta i resolvera koji koriste ove rute. Centralni audit pristupa koristi postojeći Access ugovor. Audit događaji objavljivanja pripadaju integraciji sa Lukinim delom.
- `StoredPublicationSource` čita sačuvanu definiciju iz PostgreSQL-a i validira je pri svakom novom odobrenju. REV-01 čuva tačne bajtove definicije i dodeljuje sledeći broj za istu laboratoriju. REV-02 trenutno podržava `LogAnalysis` sa konfiguracijom `event-set` verzije 1. Proverava događaje, jedinstvene ID-jeve, vremenske oznake i da referentni skup sadrži samo različite ID-jeve iz definicije. Neispravan tip ili konfiguracija daju `422`. Stari nacrt iz prototipa `exact-match` treba ponovo kreirati sa događajima i referentnim skupom. Za ranije revizije bez definicije objava vraća `503`.
- Primeni i migraciju `AddReviewDefinitions`. `POST /api/revisions/` prima `laboratoryId`, `courseId` i `definition`. Potrebni su postojeća laboratorija u vlasništvu pozivaoca, politika objave kursa i dozvola `revision.create` nad resursom tipa `course`. Dodelu te dozvole treba povezati sa timskim politikama. Poziv vraća ID revizije, verziju i hash. Definicija je fiksirana za taj nacrt, pa izmenjeni sadržaj zahteva novi nacrt.
- Veza laboratorije i kursa čuva se u `authoring.laboratories.CourseId` kroz javni `StoredLaboratory` ugovor. Migracija `AddLaboratoryCourse` ostavlja stare redove sa NULL kursom. REV kreiranje prvo proverava laboratoriju, autora i poklapanje kursa, zatim pravo nad kursom pročitanim sa servera. Neispravna veza, nepoznat kurs, tuđa ili nepostojeća laboratorija daju isti `404 not_found`. Nedostajuća dozvola daje `403`, a nedostupna PostgreSQL tabela `503 laboratory_unavailable`; nema upisa revizije ni definicije.
- Obično ažuriranje laboratorije ne menja njen kurs. Za stare laboratorije potrebno je da administrator utvrdi vezu iz pouzdanih podataka i eksplicitno dopuni NULL vrednosti kroz kontrolisanu migraciju ili administrativni postupak. Kurs se ne zaključuje iz REV zahteva, autora ili postojeće revizije.
- Detalj revizije daje pregled cilja, loga i pitanja ovlašćenom korisniku. Očekivani odgovor i kompletni snapshot bajtovi ostaju na serveru.
- Snapshot bajtovi ostaju na serveru. Revizija se po objavi vezuje za sačuvane bajtove, čak i ako se radni nacrt kasnije promeni.

Primer polja `definition` za kreiranje nacrta:

```json
{
  "type": "LogAnalysis",
  "title": "Analiza prijava",
  "goal": "Prepoznati neuspele prijave",
  "events": [
    { "id": "e1", "timestamp": "2026-01-01T08:00:00Z", "message": "Uspešna prijava" },
    { "id": "e2", "timestamp": "2026-01-01T08:01:00Z", "message": "Neuspela prijava" }
  ],
  "question": "Koji događaji pokazuju neuspelu prijavu?",
  "evaluator": { "kind": "event-set", "version": 1, "expectedEventIds": ["e2"] }
}
```

Ovaj ugovor validira konfiguraciju pre objave. Izvršavanje evaluacije nad studentskim odgovorom pripada EVAL toku.

## Provere (format 8.1)

| Zahtev | Preduslov i akcija | Očekivano | Dokaz |
| --- | --- | --- | --- |
| REV-05 | Vraćanje bez komentara, komentar uz predaju, komentar duži od 1000 znakova ili nevažeća verzija | Zahtev se odbija | `ReviewCommandTests` |
| REV-05 | Odobrenje sa obrazloženjem ili bez njega | Obrazloženje se trimuje, prazno postaje „bez komentara“ | `Parse_KeepsOptionalApproveJustification`, `Parse_TreatsMissingOrBlankApproveJustificationAsNone` |
| REV-05 / SEC-01 | Pravi PostgreSQL adapter, laboratorija iz kursa A, zahtev ili pravo za kurs B, tuđi autor ili nepoznat kurs | Dozvoljeno samo poklapanje sa stvarnim kursom; odbijeni zahtevi ne stvaraju reviziju ni definiciju | `CreateRevision_UsesPersistedLaboratoryCourse`, `CreateRevision_UnavailableLaboratoryStore_DoesNotWriteRevisionOrDefinition` |
| ADM-02 / LAB-03 | Baza pre migracije, stari podaci i ponovna primena migracije | Stari podaci sačuvani, nepoznat kurs ostaje NULL; prazan GUID se odbija | `LaboratoryCourseMigration_PreservesLegacyRowsAndRejectsEmptyCourse` |
| SEC-01 | Anonimni pozivalac ili pozivalac bez registrovane politike pozove approve | 401 ili 403 pre pristupa bazi | `ReviewAuthorizationTests` |
| REV-05 / REV-01 | Dva istovremena odobrenja sa istim ključem | Jedna objava, jedan snapshot i jedna odluka | `Approve_ConcurrentRetry_PublishesOneSnapshotAndOneDecision` |
| REV-01 / REV-02 | Objave dve definicije iste laboratorije i pokušaji sa neispravnim tipom ili referentnim skupom | Objave dobijaju brojeve 1 i 2 i različite snapshot-e. Neispravne definicije daju 422 i ostaju na pregledu. | `Publish_UsesStoredDefinitionAndValidatesEvaluator` |
| REV-02 / SEC-08 | Odobrenje nevalidnih ili promenjenih bajtova | 422 ili 409; stanje i istorija ostaju bez objave | `Approve_InvalidOrChangedSnapshot_DoesNotPublish` |
| REV-05 | Vraćanje, ponovna predaja i pokušaj starom verzijom | Komentar se čuva, a stara komanda se odbija | `ReturnThenSubmit_KeepsCommentAndRejectsStaleRetryWithNewKey` |
| REV-05 / AUD-02 | Odobrenje sa obrazloženjem na pravom PostgreSQL-u | Obrazloženje se upisuje u potvrdu operacije i vraća u istoriji odluka kao `Approved` sa brojem revizije 1 | `ApproveWithComment_StoresCommentAndShowsItInDecisionHistory` |
| REV-05 / AUD-02 | Istorija odluka sa poznatim i nepoznatim nalogom | Autor se prikazuje e-mailom, nepoznat akter ID-jem | `Detail_ShowsAccountEmailsAndFallsBackToIdForUnknownAccount` |
| REV-05 | Čitanje e-mailova iz Identity modula ne uspe | Detalj revizije se vraća, autor i akteri se prikazuju ID-jevima | `Detail_EmailLookupFails_FallsBackToIdsInsteadOfFailing` |
| REV-02 / SEC-08 | Sačuvana definicija nije ispravan JSON, recenzent otvara detalj i odobrava | Detalj bez pregleda; odobrenje `422`, revizija ostaje na pregledu bez operacije | `CorruptStoredDefinition_RejectsApproveAndHidesPreview` |
| REV-05 / OPS | Baza nije dostupna, pozivaju se detalj, lista i odobrenje | Svaki ulaz vraća `500`, bez izuzetka | `UnavailableDatabase_EveryEntryPointReturnsStorageFailure` |
| REV-05 / AUD-02 | Odluka je potvrđena, a priprema odgovora posle potvrde ne uspe | Prvi odgovor je `500`, odluka ostaje sačuvana; ponavljanje sa istim ključem vraća `200` i u istoriji ostaje jedna odluka | `ResponseFailsAfterCommit_RetryWithSameKeyReturnsStoredDecision` |
| REV-01 / OPS | Baza nije dostupna pri učitavanju definicije za objavu | Nema kandidata (odobrenje daje `503`) | `UnavailableDatabase_PublicationSourceReturnsNoCandidate` |
| OPS-01 | Učitan model i poslednja migracija | Migracija je registrovana i odgovara modelu | `ReviewOperationsMigration_MatchesRuntimeModel` |

```sh
dotnet test backend/Laboratories.Tests/Laboratories.Tests.csproj
dotnet test backend/Platform.Laboratories.Tests/Platform.Laboratories.Tests.csproj
dotnet test backend/Platform.Laboratories.IntegrationTests/Platform.Laboratories.IntegrationTests.csproj
```

Integracioni testovi pokreću privremeni PostgreSQL kroz Docker. Za evidenciju izvršenja zabeležiti datum, commit i izlaz komande.

Lokalna provera na izmenama zasnovanim na commitu `75ab42c`: prošlo je svih 28 PostgreSQL integracionih testova, uključujući istovremene zahteve, objave broj 1 i 2 i odbijanje neispravne definicije. Prošlo je i svih 15 frontend testova za revizije.

Dorada veze kursa, 20.11.2026, osnova `3900874`: backend CI postupak
`pwsh -File scripts/audit/test-postgres.ps1` završio je sa 2329 prolaznih testova,
0 neuspešnih i 70 preskočenih zbog zasebnih konfiguracija. Unutar tog postupka
prošlo je svih 57 REV PostgreSQL testova, uključujući devet novih slučajeva
za vezu kursa i migraciju. Zasebno je u privremenoj PostgreSQL bazi primenjena
migracija i prošlo svih 9 LAB persistence testova koji su u glavnom postupku
preskočeni. Pojačani regresioni scenario sa pravom i politikom drugog kursa
završio je sa 6/6 prolaznih slučajeva. Migracija nije primenjena na razvojnu bazu.

Pri ponovnom pregledu dodat je i scenario nedostajuće politike kursa, a nedostupnost
LAB skladišta proverava se stvarnim HTTP pozivom uz generičan odgovor 503.
Završni REV PostgreSQL paket ima 58 prolaznih testova. Ponovljen ceo backend CI
postupak završio je sa 2330 prolaznih, 0 neuspešnih i 70 preskočenih testova.
