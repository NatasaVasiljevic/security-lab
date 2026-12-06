# AUT-04 i AUT-07 — šta student sme da vidi u laboratoriji

| Stavka | Vrednost |
|---|---|
| Tim | Tim 6 |
| Zahtevi | AUT-04 (J): klijentu se nikada ne isporučuju tačni odgovori unapred.<br>AUT-07 (П): pregled pre objave otkriva samo ono što student sme da vidi.<br>Povezano: AUD-01, AUD-03, ACC-02, ACC-05, SEC-01, SEC-02, OPS-08 |
| Status | Obe celine su završene i spojene na `main`: studentski prikaz, pregled pre objave, čitanje ključa (evaluator), upis ključa kroz HTTP i ekran, objava i arhiviranje, trajni audit, članstvo nad ACC-02 i rad nad PostgreSQL-om. Modul ne koristi izuzetke za očekivane greške (#323). Stanje objave dolazi iz stub-a, jer stvaran izvor još ne postoji (vidi [Granice integracije](#granice-integracije)). |
| Projekat | `backend/Platform.LabVisibility`, kontroleri u `backend/Platform.Api/Controllers/LabVisibility`, ekrani u `frontend/src/labs` |
| Studenti | PR 6/2023 Kovačević Dušan (koordinator)<br>PR 22/2023 Vladimir Gajić<br>PR 7/2023 Antonić Luka<br>PR 20/2023 Stojanović Uroš<br>PR 67/2023 Cvetojević Ninko<br>PR 73/2023 Danilo Ferjuc |

## Odgovornost i granice

- **AUT-04:** javni sadržaj laboratorije i evaluator ključ su dva odvojena tipa (`LabPublicContent`, `EvaluatorKey`) i dve odvojene tabele (`lab_public_content`/`lab_public_task` i `lab_evaluator_key`). Javni redovi nemaju navigaciju ni strani ključ ka ključu; jedina veza je strani ključ iz `lab_evaluator_key` ka zadatku (`lab_public_task`), koji drži ključ i zadatke usklađenim. Ključ izlazi samo kroz `EvaluatorKeyReader`, u procesu, posle odluke o pristupu. Ne postoji HTTP endpoint koji vraća ključ; nastavnik ga samo upisuje.
- **AUT-07:** pregled i studentski prikaz pravi isti `StudentViewProjector`, koji ključ nikad ne dobija. Nastavnik kursa vidi tačno ono što bi student video posle objave.
- **Povezanost celina:** objava (nacrt → objavljena) je dozvoljena samo kad ključ pokriva tačno sve zadatke, a posle objave se ključ više ne menja (`409`), ni kada se objava i upis dese istovremeno (T27).
- **Van naše odgovornosti:** pravljenje i izmena nacrta (AUT-01/AUT-06, tim 11), objava revizije (REV), ocenjivanje (EVAL), skladište audita (AUD, tim 12), članstvo na kursu (ACC-02), odluka o pristupu (tim 3), dodele zadataka (ASN).

### Tokovi

| Tok | Ko | Ishod |
|---|---|---|
| `GET /api/labs/{id}/student-view` | upisan student ili nastavnik kursa, samo objavljena laboratorija | `200` sa javnim poljima; inače `404` (isto za zabranjeno i nepostojeće); bez identiteta `401` |
| `GET /api/labs/{id}/preview` | nastavnik kursa | `200` sa javnim poljima i stanjem; svi ostali `404`; bez identiteta `401`; `Cache-Control: no-store` |
| `PUT /api/labs/{id}/evaluator-key` | nastavnik kursa, samo nacrt | `204` bez tela; objavljena ili arhivirana `409`; neispravan ključ `400` sa kodom; ostali `404`; bez identiteta `401`; uvek `Cache-Control: no-store`, i kad CSRF odbije zahtev |
| `EvaluatorKeyReader.ReadAsync` (u procesu) | evaluator (`system:evaluator`) i nastavnik kursa | ključ ili `null` bez razloga |
| `ApplyLabPublication` (u procesu) | sinhronizacija sa vlasnikom objave (`system:publication-sync`) | nacrt → objavljena (samo uz potpun ključ), objavljena → arhivirana; sve ostalo se odbija i upisuje u audit |

## Ugovori

| Ugovor | Šta radi | Pravilo |
|---|---|---|
| `ILabPublicContentReader` | javni sadržaj laboratorije po ID-ju | po tipu ne može da vrati odgovor; oštećen red u bazi daje `null` i alarm |
| `IEvaluatorKeyStore` | čita i čuva ključ | koriste ga samo `EvaluatorKeyReader` i `SaveEvaluatorKey`; kontroleri ga ne dobijaju (arhitekturni test). `SaveAsync` vraća rezultat: `lab.state_changed` kada je laboratorija objavljena u međuvremenu |
| `IEvaluatorKeyCoverage` | ID-jevi zadataka koji imaju odgovor | služi za proveru potpunog ključa pri objavi; nikad ne vraća odgovore |
| `ICourseMembership` | uloga na kursu (`None`, `Student`, `Teacher`) | van Development-a i Testing-a adapter nad ACC-02 (`AccCourseMembership`); asistent je `None` (#299); nedostupan izvor je `None` (fail-closed) |
| `ILabPublicationSource` | stanje objave od vlasnika objave | nosi samo stanje; nepoznata laboratorija `null`; **stub** (#418) |
| `ILabPublicationStateStore` | uslovna promena stanja | `UPDATE … WHERE state = očekivano`; tuđa promena se ne prepisuje |
| `ILabVisibilityAudit` | bezbednosni događaj | adapter nad `ITrustedAuditWriter` (AUD, tim 12): fiksni kodovi, sopstveni rok od 1 s, kurs iz pouzdanog izvora, bez sadržaja |
| `LabVisibilityResult<T>`, `LabVisibilityErrorCodes` | ishod očekivane greške | `Success` ili `Failure(code)`; svi kodovi na jednom mestu (#323) |
| `LabVisibilityActions.All` | radnje pristupa: `lab.student.view`, `lab.preview`, `lab.key.read`, `lab.key.write` | registrovane kod tima 3; bez politike se odbijaju |
| `LabVisibilityActions.Audited` | `All` + `lab.publication.publish`, `lab.publication.archive` | samo ove radnje idu u trajni audit |
| `EvaluatorPrincipal`, `PublicationSyncPrincipal` | servisni subjekti (`system:evaluator`, `system:publication-sync`) | nisu GUID, pa ih korisnik iz sesije ne može dobiti |

HTTP ugovori i kodovi grešaka: [docs/contracts/LabVisibility-KT2.md](../contracts/LabVisibility-KT2.md). Audit događaj `lab.visibility.accessed`: [docs/components/audit/CONTRACTS.md](audit/CONTRACTS.md).

Identitet dolazi iz serverske sesije (`IIdentityContext`), nikad iz tela, rute ni query stringa. Autorizacija ide preko `IAccessDecision` (tim 3) nad konkretnom laboratorijom.

## Dijagram arhitekture

```mermaid
flowchart TB
  FE[Frontend: studentski prikaz, pregled, forma za ključ]
  subgraph API[Platform.Api]
    C1[GET student-view]
    C2[GET preview]
    C3[PUT evaluator-key]
    HM[LabVisibilityHttpMapper]
  end
  subgraph LV[Platform.LabVisibility]
    U1[GetStudentLabView]
    U2[PreviewStudentView]
    U3[SaveEvaluatorKey]
    U4[ApplyLabPublication]
    P[StudentViewProjector]
    K[EvaluatorKeyReader]
    R[ILabPublicContentReader]
    S[IEvaluatorKeyStore]
    CV[IEvaluatorKeyCoverage]
    ST[ILabPublicationStateStore]
    M[AccCourseMembership]
    AU[AuditWriterLabVisibilityAudit]
  end
  ACC[IAccessDecision, tim 3]
  MEM[IMembershipReader, ACC-02]
  AUD[ITrustedAuditWriter, AUD]
  SRC[ILabPublicationSource: stub]
  EV[Evaluator, EVAL: nije implementiran]
  FE --> C1 --> U1
  FE --> C2 --> U2
  FE --> C3 --> U3
  C1 & C2 & C3 --> HM
  U1 & U2 & U3 & K --> ACC
  ACC -. politike .-> M --> MEM
  U1 & U2 --> R
  U1 & U2 --> P
  U3 --> S
  EV -.-> K --> S
  SRC --> U4
  U4 --> CV
  U4 --> ST
  U1 & U2 & U3 & U4 & K --> AU --> AUD
```

Jedini put do ključa je `EvaluatorKeyReader`, i nijedan kontroler ne zavisi od njega ni od `IEvaluatorKeyStore`. Rezultat use case-a se u HTTP odgovor prevodi na jednom mestu (`LabVisibilityHttpMapper`).

## Dijagram toka podataka

Pun DFD sa tokovima F1–F8 i granicama poverenja G1–G4 je u [modelu pretnji](AUT-04-AUT-07/threat-model.md). Sažeto:

```mermaid
flowchart LR
  subgraph G1[G1: browser, nepouzdano]
    ST[Student]
    NA[Nastavnik]
  end
  subgraph SRV[Server]
    API[Platform.Api + LabVisibility]
    DEC[Odluka o pristupu]
    PROJ[Projekcija javnih polja]
  end
  subgraph G3[G3: baza]
    PUB[(javni sadržaj)]
    KEY[(lab_evaluator_key)]
  end
  subgraph G2[G2: drugi timovi]
    ACC[Access, ACC-02]
    AUD[(AUD)]
    REV[Vlasnik objave: stub]
  end
  ST -->|sesija| API
  NA -->|sesija; ključ samo upis| API
  API --> DEC --> ACC
  PUB --> PROJ --> API
  API -.->|ključ, posle dozvole| KEY
  REV -->|samo stanje| API
  API -->|radnja, laboratorija, kurs, akter, ishod| AUD
  API -->|samo javna polja; 204 bez tela| G1
```

## Bezbednosni zahtevi

- **Serverska kontrola pristupa (SEC-01, ACC-05):** svaka radnja ide kroz `IAccessDecision` nad konkretnom laboratorijom. Politike:
  - `StudentViewPolicy`: upisan student ili nastavnik kursa, samo objavljena laboratorija;
  - `LabPreviewPolicy`: nastavnik kursa;
  - `EvaluatorKeyPolicy`: evaluator ili nastavnik kursa;
  - `EvaluatorKeyWritePolicy`: nastavnik kursa, samo nacrt.

  Uloga se čita pri svakom zahtevu iz ACC-02, pa uklonjen ili suspendovan član gubi pristup već na sledećem zahtevu.
- **Isti odgovor za zabranjeno i nepostojeće:** `404` sa istim telom, i na API-ju i na ekranu.
- **Validacija ulaza:** ključ mora da pokrije tačno zadatke laboratorije. Odbijaju se nepoznat zadatak, duplikat, zadatak bez odgovora, prazan i predugačak odgovor. Telo upisa je ograničeno na 4 MiB pre deserializacije (`413`, use case se ne poziva); to sa rezervom prima ključ od 128 zadataka sa najdužim odgovorima na ćirilici. Forma za `413` prikazuje fiksnu poruku i zadržava unos. Greška nosi samo kod iz `LabVisibilityErrorCodes`; nepoznat kod se ne šalje klijentu, nikad ni poslat odgovor.
- **Osetljivi podaci (SEC-02, AUD-03):** odgovori ne idu u `ToString`, log, poruku greške ni audit. Audit nosi samo radnju iz liste, ID laboratorije, kurs, aktera i fiksni kod. Odgovori studentskog prikaza, pregleda i upisa ključa imaju `Cache-Control: no-store`. Domenski tip ključa i red baze izostavljaju odgovore iz JSON serijalizacije. Forma na frontendu ključ samo šalje (`PUT`), nikad ga ne čita, i prazni polja posle slanja.
- **Integritet:** posle objave se ključ ne menja (`409`). Upis ključa u istoj transakciji zaključava red stanja laboratorije (`SELECT … FOR UPDATE`) i proverava da je i dalje nacrt, pa istovremena objava ne može da promeni ključ posle objave (T27). Brisanje starog i upis novog ključa su u jednoj transakciji, a promena stanja objave je uslovna. Objava broji samo zadatke sa upotrebljivim odgovorom u bazi, a stanje iz baze se prihvata samo kao tačan naziv (`Draft`, `Published`, `Archived`).
- **Ispad suseda:** nedostupan ACC-02 daje odbijanje (`membership.unavailable`, uloga `None`). Ispad ili zastoj AUD-a ne menja odluku; posle 1 s diže se alarm bez sadržaja. Oštećen red u bazi daje `null` (laboratorija nedostupna, ključ ne postoji) i alarm samo sa ID-jem i kodom.
- **Bez izuzetaka (#323):** očekivane greške su `LabVisibilityResult` sa kodom. Izuzetak zavisnosti (baza, AUD, ACC-02) hvata se samo na granici modula i postaje rezultat; otkazivanje pozivaoca se propagira.
- **Korelacija (OPS-08):** svaki zapis nosi correlation ID iz zahteva.

Pretnje, kontrole, testovi i preostali rizik po scenariju su u [threat-model.md](AUT-04-AUT-07/threat-model.md).

## Odluke (ADR)

| ADR | Odluka |
|---|---|
| [ADR-001](AUT-04-AUT-07/adr/ADR-001-odvojen-evaluator-kljuc.md) | Ključ je poseban tip i posebna tabela; jedini put do njega je `EvaluatorKeyReader` |
| [ADR-002](AUT-04-AUT-07/adr/ADR-002-trajni-audit.md) | Trajni audit preko `ITrustedAuditWriter`, sa fiksnim kodovima, listom radnji i sopstvenim rokom; upis ključa ne zavisi od audita |
| [ADR-003](AUT-04-AUT-07/adr/ADR-003-izvor-clanstva.md) | Članstvo iz ACC-02 van Development-a i Testing-a; in-memory samo za razvoj i testove |
| [ADR-004](AUT-04-AUT-07/adr/ADR-004-rezultat-umesto-izuzetka.md) | Očekivane greške su rezultat sa kodom, a ne izuzetak (#323) |

## Granice integracije

| Tim / modul | Šta koristimo | Stanje |
|---|---|---|
| Tim 3, `Platform.Access` | `IAccessDecision`, katalog radnji, registar politika | pravi, sa `main` |
| IDN | `IIdentityContext`, status naloga, MFA | pravi, sa `main` |
| ACC-02 | `IMembershipReader` | pravi adapter (`AccCourseMembership`) |
| AUD, tim 12 | `ITrustedAuditWriter` | pravi adapter, testiran nad PostgreSQL-om (`LabVisibilityAuditPostgresTests`) |
| AUT-01/AUT-06, tim 11 | nacrt bez ključa | potvrđeno u #225 |
| REV i LAB | stanje objave (`ILabPublicationSource`) | **stub** (`StubLabPublicationSource`), dogovoreno u #418 |
| EVAL | poziv `EvaluatorKeyReader` | **ne postoji**: nijedan tim nema EVAL; reader je spreman i testiran |
| ASN | uslov aktivne dodele | **van naše rute**: pravilo ASN-02 ostaje u toku dodela i pokušaja (#307) |

**Stanje objave je stub i ne predstavlja se kao prava integracija.** Odgovor REV-a u #418: `Published` dolazi iz `revision.approve` (poslednji approve po laboratoriji u `ReviewOperations`), a `Archived` iz LAB modula (`LabStatus.Archived`). Gotov čitač ni događaj ne postoje. Sadržaj laboratorije kod nas trenutno ne dolazi iz LAB/Authoring skladišta, pa adapter nad REV tabelama ne bi imao laboratorije sa kojima se poklapa. Put za prelazak sa stub-a:

1. Dogovor o zajedničkom `LabId` za LAB, REV i LabVisibility (#405).
2. Adapter koji implementira `ILabPublicationSource` nad REV i LAB podacima i poziva `ApplyLabPublication` sa `PublicationSyncPrincipal`.
3. Ugovorni test: nepoznata laboratorija → `null`; poznata → tačno stanje; ugovor ne nosi odgovore.
4. `StubLabPublicationSource` ostaje samo za testove.

Do tada `ApplyLabPublication` postoji i testiran je (`ApplyLabPublicationTests`, `LabPublicationFlowHttpTests`, `LabVisibilityPostgresConcurrencyTests`), ali ga van testova ništa ne poziva.

## Poznata ograničenja

- **Stanje objave i EVAL:** vidi [Granice integracije](#granice-integracije).
- **Audit i upis ključa nisu atomski:** ključ se sačuva i kada audit nije dostupan; gubitak zapisa otkriva alarm (ADR-002, T9). Prvi upis posle pokretanja, dok se veza ka bazi audita tek otvara, može da pređe rok od 1 s i završi kao alarm.
- **InMemory skladište nema T27 zaključavanje:** služi za testove i lokalni rad bez baze. Dokaz zaključavanja je PostgreSQL test (`LabVisibilityPostgresConcurrencyTests`).
- **`IEvaluatorKeyStore` ima i čitanje i upis:** čitač koristi samo čitanje, a upis samo upis. Podela na dva interfejsa bi bila čistija (ISP), ali bi pred rok dirala mnogo testova bez promene ponašanja.
- **Nalazi bezbednosnog pregleda koje nismo ispravili** (B01, B02, B04, E01, F01, E02, F04, `CHECK` u bazi): obrazloženje i popravka za svaki su u [modelu pretnji](AUT-04-AUT-07/threat-model.md#preostali-rizici-koje-prihvatamo).

## Dokaz rada

### Doprinosi po članu

| Student | Deo | PR-ovi | Dokument |
|---|---|---|---|
| Kovačević | kostur i ugovori modula, pristup ključu, KT2 ugovori, trajni audit, model pretnji, članstvo nad ACC-02, test najmanjih privilegija evaluatora, tip rezultata (#323), audit i članstvo bez izuzetaka, SOLID (DIP) za use case-ove i demo seed, koordinacija sa REV i Access timom (#307, #418), završna dokumentacija i demo uputstvo | #44, #75, #127, #225, #226, #246, #318, #355, #417, #464, #521, #552 | [evaluator-key-access.md](AUT-04-AUT-07/evaluator-key-access.md), [threat-model.md](AUT-04-AUT-07/threat-model.md) |
| Gajić | domen i `StudentViewProjector`, upis ključa (use case i politika), domen bez izuzetaka, ključ izostavljen iz JSON-a (B09) | #60, #235, #457, #563 | [domain-split.md](AUT-04-AUT-07/domain-split.md), [evaluator-key-write.md](AUT-04-AUT-07/evaluator-key-write.md) |
| Antonić | EF Core, migracija, odvojene tabele, testovi nad PostgreSQL-om, reset skripta, demo nastavnik, T27 zaključavanje, skladišta bez izuzetaka, samo tačni nazivi stanja (B08) | #102, #245, #428, #443, #486, #554 | [persistence.md](AUT-04-AUT-07/persistence.md) |
| Stojanović | API za studentski prikaz, HTTP upis ključa, mapiranje rezultata u HTTP, `no-store` za studentski prikaz (B05), ograničenje veličine upisa (B07) | #153, #346, #487, #567, #569 | [student-view-api.md](AUT-04-AUT-07/student-view-api.md) |
| Cvetojević | pregled pre objave, objava i arhiviranje, stroga ACC-05 zaštita ruta (`LabVisibilityEntryPolicy`), objava bez izuzetaka, objava samo sa upotrebljivim odgovorima (B03) | #125, #193, #274, #473, #555 | [preview.md](AUT-04-AUT-07/preview.md) |
| Ferjuc | ekrani za prikaz i pregled, forma za ključ, samo javna polja na klijentu (F02), bezbedni ID-jevi zadataka u formi (F03) | #164, #358, #470, #556, #562 | [frontend.md](AUT-04-AUT-07/frontend.md) |

Postupak rada i tehničke review-e svako opisuje u svom dokumentu. Upotreba alata veštačke inteligencije (pravila polaganja, 10.1): [ai-usage.md](AUT-04-AUT-07/ai-usage.md).

### Pokretanje

```bash
dotnet build backend/SecurityLab.slnx
dotnet test backend/Platform.Tests/Platform.Tests.csproj --filter "FullyQualifiedName~Platform.Tests.LabVisibility"
powershell -ExecutionPolicy Bypass -File scripts/test-labvisibility-postgres.ps1
cd frontend && npx vitest run src/labs
```

Uputstvo za demonstraciju (priprema, normalan i negativan scenario, ko šta objašnjava): [demo.md](AUT-04-AUT-07/demo.md).

Demo podaci: `powershell -ExecutionPolicy Bypass -File scripts/labvisibility-reset.ps1` (README, korak 5). Laboratorija `4444…` je objavljena, `5555…` je nacrt. Nastavnik demo kursa je `teacher@example.com` (posle jednokratnog MFA upisa, vidi [preview.md](AUT-04-AUT-07/preview.md)).

### Testovi i rezultati

Tabela zahtev → test → rezultat, sa datumom i verzijom koda: [test-evidence.md](AUT-04-AUT-07/test-evidence.md).
