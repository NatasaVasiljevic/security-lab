# Team 21 — integracioni handoff (ACC-01 / ACC-06)

Pripremio: Team 21 Član 2, 2026-12-01 (INT-PREP-01 do INT-PREP-04). Dokument opisuje konsolidovanu M2 isporuku Članu 1, pre interne M1 + M2 integracije i pre spajanja sa `main`-om.

**Dopuna 2026-12-03:** završna integracija je na `feature/team21-final-submission`; vidi [README, Final submission](README.md#final-submission-2026-12-03).

**Dopuna 2026-12-02 (BL-DOC-01):** sekcije 1–13 ostaju istorijski snimak od 2026-12-01, uz ispravke označene „Stanje 2026-12-02“.
- **Trenutno stanje:**
  - Član 1 je spojio M2 isporuku u `feature/team21-final-integration` (`6d97bdcd`).
  - Završni M2 BL zadaci su na `fix/team21-m2-final` (`4e5f0b79`) i `fix/team21-m2-sh-01` (`1357fef7`).
  - Najnovija zajednička grana je `feature/team21-bl-sh-01-verified` (`71e54728e14adfb771ffa941a44f19cb9ee6295c`), koju je napravio i formalno potvrdio Član 1. Prema njegovom izveštaju, integracija BL-SH-01 i transakcioni audit grupa su provereni (runner `All` 104/104 na Windows-u, §11.0). Član 1 je odobrio i dokumentacionu granu `fix/team21-m2-doc-01` od ove osnove.
  - Prijavljeni lokalni rad Člana 1 (BL-M1-04, centralni audit odbijanja, BL-M1-06) nije na ovoj osnovi; vidi [`kt2-member2/HANDOFF.md`](kt2-member2/HANDOFF.md) §6.
  - Ništa od toga nije u `main`-u.
- **Važeći M2 dokazi i blokeri:** [`kt2-member2/README.md`](kt2-member2/README.md) i [`kt2-member2/HANDOFF.md`](kt2-member2/HANDOFF.md).

## 0. Oznake pouzdanosti

| Oznaka | Značenje |
|---|---|
| **POTVRĐENO** | Provereno u Git istoriji, u kodu ili stvarnim izvršavanjem testova (navedeno gde) |
| **SIMULIRANO** | Rezultat `git merge-tree`, bez stvarnog spajanja i bez build-a; promene API-ja koje Git ne vidi nisu uključene |
| **PRIJAVLJENO** | Tvrdnja autora PR-a, korisnika ili dokumenta koja ovde nije ponovo proverena |
| **NA ČEKANJU** | Provera koja nije izvršena |

## 1. Reference (fetch 2026-12-01)

| Uloga | Grana | SHA |
|---|---|---|
| M2 baseline (odobren) | `feature/acc-m2-final-fixes` | `19a80f437fdda643fe41cf9e20d9b33a5b1b58ba` |
| ACC-01 frontend, PR #367 | `feature/acc01-frontend-final-alignment` | `925c226142847c65bbff9b3aef7a36abc2ddad08` |
| ACC-06 frontend, PR #369 | `feature/acc06-frontend-final-alignment` | `5eff7c9224de96e32869554dfbbfe82e53db1e3b` |
| **Konsolidovana M2 isporuka** | `integration/team21-m2-consolidated` (lokalno, nije push-ovana) | vidi `git log`; sadrži sve iznad i dokument modela kursa |
| M1 baseline | `feature/acc-integration-member1` | `1d7dacd365257289eb7e11f314e5f44259d69324` |
| Pending M1 AUD | `feature/acc-integration-m1-09` | `4598c58382bfbc4c9c1f143ee3efaac0e5cc5b16` |
| `main` | `main` | `d074e87601211e0e5b6b2de0c8b2602650adbfe0` |

M1 i `main` se menjaju dok traje rad; od INT-PREP-02 M1 je prešao `edbf4510` → `da2edce0` → `1d7dacd3`, a `main` `329c2465` → `d074e876`. Pre svakog koraka ponovo proveriti SHA.

## 2. Vlasništvo

| Ko | Odgovornost |
|---|---|
| **Član 1** (`Donvlepa`) | Završava M1; radi internu M1 + M2 integraciju; vlasnik `Program.cs`, `SessionCheckMiddleware`, Team 21 Integration adaptera (`Platform.Api/Modules/Team21/Integration`), deljenog DI-ja, ACC-01 backenda, AUD integracije, PostgreSQL infrastrukture (M1-10) i CI-ja |
| **Član 2** (`Predrag Radanovic`) | Vodi završnu međutimsku integraciju i proveru pre `main`-a; vlasnik ACC-06 backenda, Team 21 frontend transporta (`api/team21Http.ts`, `hooks/useTeam21Action.ts`), M2 testova i dokumentacije |
| **Aleksandar Skopljak** (`aleksandarskopljak`) | ACC-01 frontend: originalni autor (PR #86, #158) i završno usklađivanje (PR #367) |
| **Milan Žilić** (`Migee12`) | ACC-06 frontend: originalni autor (PR #84) i završno usklađivanje (PR #369). Vezu imena i Git naloga naveo je vođa integracije |
| Drugi timovi | ACC-02 (članstvo), ACC-05 (Access), ACC-07 (delegacije), IDN, AUD (Team 12), ASN (Team 13/15), LAB (Team 13), AUT-05/AUT-10 (tim nije dodeljen) |

Član 2 ne menja fajlove Člana 1; potrebne izmene u njima predlaže ovde (§6, §7).

## 3. Matrica doprinosa

Commit-ovi na Team 21 putanjama, provereno po pretku i po patch-u (POTVRĐENO).

| Autor (Git) | Doprinos | U konsolidovanoj M2 isporuci |
|---|---|---|
| Ignjat Radojičić | ACC-01 (PR #134), ACC-06 (PR #34, PR #135) | da (osnova) |
| Predrag Radanović (Član 2) | ACC-01/06 testovi (PR #122), M2-01 do M2-10, T1, RP-03, L4, T3, M2-04-FINAL, integracija | da |
| Donvlepa (Član 1) | integracija (PR #150), M1-01 do M1-12 | delimično (KT1 deo); M1 baseline se spaja posebno (§10) |
| Luka Nikolić (`Luka Nikolic`, `Luka`) | ACC-01 API (`feature/acc01-api`, PR #258; PR #59 otvorio nalog `nluka4`, veza NEPROVERENO) | u M1 baseline-u |
| aleksandarskopljak | ACC-01 frontend: PR #86, #158, **PR #367** (`925c2261`) | da, sa originalnim commit-om i autorom |
| Migee12 | ACC-06 frontend: PR #84, dijagrami `e0dd8be8`, **PR #369** (`202e533d`, `5eff7c92`) | da, sa originalnim commit-ima i autorom |
| donovina | ACC-01 model i baza (PR #52), dokument modela (`12a08a23`) | da; kopija `702254ec` sa originalnim autorom, datumom i oznakom izvora |
| VukVranjes1, StefanT56 | ACC-06 model i backend upravljanja grupama, dijagrami | da (osnova) |

Napomene:
- `feature/ACC-01-CourseModel` (srdjanlazarevic11) nije deo Team 21 strukture (pripadnost timu NEPROVERENO); zamenjen je modelom iz PR #52.
- `docs/team-21/ACC-01-Nikola*.md` su ušli kroz PR #158; originalni autor iz imena fajla nije potvrđen u Git istoriji.

## 4. Konsolidovana M2 isporuka

### 4.1 Sastav (POTVRĐENO)

| Korak | Commit | Sadržaj |
|---|---|---|
| osnova | `19a80f43` | odobreni M2 baseline |
| merge PR #367 (`--no-ff`) | `c79a3f11` | `925c2261` (aleksandarskopljak): dijalog za arhiviranje sa fokusom i `Escape`, ARIA atributi u formi, prikaz arhiviranog kursa, CSS, 64 nova testa, dokumentacija |
| merge PR #369 (`--no-ff`) | `f569ca47` | `202e533d`, `5eff7c92` (Migee12): dijagrami usklađeni sa sesijom i Result Pattern-om, poruka za naziv grupe duži od 100 znakova, 5 novih testova |
| cherry-pick | `702254ec` | `docs/team-21/ACC-01-COURSE-MODEL.md` (autor donovina, izvor `12a08a23`) |
| dokumentacija | sledeći commit | ovaj dokument; dopuna u `acc01-frontend/PROJECT_COMPONENT.md` (§4.3); ažurni brojevi u `kt2-member2/*` |

Oba PR-a ciljaju `feature/acc-m2-final-fixes`, imaju 0 zajedničkih fajlova i spajaju se bez konflikta. Na dan 2026-12-01 PR #367 i #369 bili su otvoreni, bez odobrenog review-a. **Stanje 2026-12-03:** oba su spojena u `feature/acc-m2-final-fixes` (#367 2026-12-01 u 18:26 UTC, #369 u 18:34 UTC; spojio `Invincible-pedkeee`), POTVRĐENO preko GitHub API-ja. Uspešan GitHub Actions za oba je **PRIJAVLJENO** od vođe integracije; statusi provera nisu mogli da se pročitaju sa stranica.

### 4.2 Pregled doprinosa (POTVRĐENO u diff-u)

| Provera | PR #367 (ACC-01) | PR #369 (ACC-06) |
|---|---|---|
| Transport, auth, CSRF (`api/*`, `hooks/*`, `auth/*`) | nepromenjen | nepromenjen (samo stavka u katalogu `acc06.ts`) |
| Backend | bez izmena | bez izmena |
| Zastareli ili zaštićeni podaci (T1: `dropProtected`, `applyCourses`, `afterFailedChange`) | logika nepromenjena; izmene su formatiranje i fokus | — |
| Uklonjeni testovi | nijedan (svih 17 ranijih naziva u `CoursesPage.test.tsx`, ukupno 19 slučajeva, postoji) | nijedan (12 + 9 ranijih naziva postoji) |
| Result Pattern | nove komponente ne pozivaju API; API pozivi i dalje vraćaju `Team21Result` | nova poruka u katalogu; tip rezultata isti |
| SOLID | `ArchiveCourseDialog` izdvaja dijalog (SRP). Napomene, nisu blokeri: `CourseForm.getInvalidField` poziva `validateCourse` sa veštačkim vrednostima da bi odredio polje (logika pravila je udvojena po redosledu); `CoursesPage` traži dugme za vraćanje fokusa preko `querySelectorAll` i `aria-label` umesto ref-a | bez primedbi |
| Statička provera bez `throw` | lista od 8 modula je ista; `ArchiveCourseDialog.tsx` i `CourseForm.tsx` nisu na listi (ne zovu API) | ista lista pokriva ACC-06 module |
| Sitnica | — | `acc06.ts` nema novi red na kraju fajla |

Odsustvo reči `throw` i `catch` **nije** dokaz Result Pattern-a ni usklađenosti sa kriterijumima eliminacije. Result Pattern dokazuju testovi ugovora (`team21Http.test.ts`, „result contract"), a kriterijumi eliminacije su NA ČEKANJU (§12).

### 4.3 ACC-01 dokumentacija: usklađivanje
- Važe Aleksandrovi konačni dokumenti iz PR #367: `acc01-frontend/PROJECT_COMPONENT.md`, `ACC01_Component_Architecture.md` i `ACC01_Data_Flow.md`. Tačno opisuju sesiju, CSRF, `Team21Result` i `useTeam21Action`.
- Predlozi Člana 2 iz INT-PREP-02 **nisu uvezeni**; ostaju samo lokalno na `feature/acc-team21-handoff`, kao istorija.
- Iz predloga su preneti samo podaci koji su nedostajali, kao jasno označena dopuna (§17 `PROJECT_COMPONENT.md`):
  - atribucija naknadnih izmena Člana 2 (`c25a5959`, `649d7671`, `51996c97`);
  - status Playwright testova T01–T18 i PR #267;
  - napomena da je §13.6 pretraga ključnih reči, a ne provera kriterijuma eliminacije.
- Aleksandrov tekst nije menjan.

### 4.4 PR #267
Ostaje otvoren. Njegov sadržaj je zamenjen autorovim PR #367 (isti autor, novija verzija usklađena sa M2). Zatvaranje je odluka autora; preporuka je zatvoriti ga kao zamenjen sa PR #367.

## 5. Dokument modela kursa (donovina): mesta za proveru Člana 1

`docs/team-21/ACC-01-COURSE-MODEL.md` je preuzet bez izmena (POTVRĐENO: isti blob kao `12a08a23`). Zastarela ili istorijska mesta (vlasnik ACC-01 backenda, Član 1):

| Odeljak | Tvrdnja | Trenutno stanje (POTVRĐENO u kodu) |
|---|---|---|
| „Razvojni i testni podaci" | registracija API-ja ne poziva seed; poziv je eksplicitan | M2-05: `DemoSeedHostedService` poziva `CourseDevelopmentSeed.SeedAsync` samo u Development-u uz `Team21:DemoSeed:Enabled=true` |
| „Kreiranje" i „Arhiviranje" | konstruktor i `Archive` odbijaju neispravan ulaz izuzecima | tačno za trenutni `Course.cs`, ali u sukobu sa otvorenom odlukom o Result Pattern-u (RP-BE) |
| „Granice integracije" | identitet i politika kursa imaju razvojne implementacije | M1 dodaje `SessionAccountStatusReader`, `Team21CourseMembershipReader` i `Team21CourseAuthorization`. Stanje 2026-12-02: uspešne izmene grupa pišu centralni audit u istoj transakciji (za kurseve PRIJAVLJENO, §6.1); odbijanja su i dalje samo log (B8) |
| „Granice integracije" | servis za upis mora proveriti status kursa | raniji nalaz: ACC-02 ne koristi `CourseEnrollmentPolicy`; ovde NEPROVERENO |
| „Rezultati provera" | 95 testova (2026-11-25) | istorijski; trenutni brojevi su u §11 |

## 6. Otvorena pitanja za Člana 1

### 6.1 M1-09 AUD katalog još nije u M1 baseline-u
`4598c583` ne nalazi se u `1d7dacd3` (POTVRĐENO). Dok se ne spoji i ne poveže adapter, `IAuditTrail` i `IVisibilityAuditWriter` pišu samo u log (B8).

**Stanje 2026-12-02:**
- Uspešne ACC-06 grupne izmene pišu centralni audit u istoj transakciji: Član 1 `TransactionalGroupAudit` (registrovan u `Program.cs`); Član 2 `1357fef7`, gde `GroupService` zahteva `IGroupMutationAudit` i radi commit tek posle potvrđenog upisa (POTVRĐENO u kodu `71e54728` i testovima na `1357fef7`).
- Za ACC-01 Član 1 registruje `TransactionalCourseAudit` (POTVRĐENO u `Program.cs`); atomičnost kursa i audita je PRIJAVLJENA u #321 (komentar 7321552124) i ovde nije ponovo proverena.
- `IAuditTrail` (Denied) i `IVisibilityAuditWriter` i dalje pišu samo u log.
- Mapiranje na `access.denied` je odobreno u #321 (komentar 7357193135), ali nije implementirano (B8).

### 6.2 Adapter članstva pretvara svaku grešku u `null`
`Team21CourseMembershipReader.cs` na `1d7dacd3`, linije 27–30 (POTVRĐENO): `catch (Exception error) when (error is not OperationCanceledException) { … membership = null; }`.
- Otkaz izvora postaje „nije član", pa ACC-06 odgovara sa 404 i audit beleži `NotCourseMember`. Sistem ostaje zatvoren, ali razlog u auditu nije tačan.
- ACC-06 obrada tehničkog otkaza (`Error.Internal`, 500 sa fiksnom porukom) se za ovaj izvor nikad ne aktivira.
- Hvata se i programerski defekt.

**Predlog:** propustiti tehničke izuzetke izvora; ACC-06 ih obrađuje na granici čitača.

**Stanje 2026-12-02:**
- Isti obrazac (`catch (Exception)` → `null`) postoji i na `71e54728` (POTVRĐENO u kodu).
- Stavka se vodi kao BL-M1-04 (Član 1, u koordinaciji sa Team 10; #321, komentar 7357475115) i **na zajedničkoj osnovi nije rešena**. Team 10 je prihvatio ugovor `ICourseMembershipLookup` (PR #408, komentar 7358144956); implementacija je PRIJAVLJENA samo lokalno (`feature/team21-bl-m1-04`, `1790f36e`) i nije integrisana.
- `GroupService` za tehnički otkaz sada vraća 503 (`ed49b356`), ali ovaj izvor otkaz i dalje ne javlja, pa se ovde ništa ne menja dok BL-M1-04 ne uvede poseban ishod „nedostupno“.

### 6.3 `CanReview` je uvek `false`
Isti adapter, linija 51 (POTVRĐENO). Asistent sa pravom pregleda (L4) van testova nikad ne vidi ograničene materijale. Ponašanje je zatvoreno, ali odstupa od ACC-06 pravila iz M2-08 H10. **Potrebna je potvrda ugovora sa ACC-07.**

### 6.4 HTTP 403 u ručnoj proveri (PR #367, §13.3)
- Aleksandar je ručno pokrenuo M2 frontend i backend (PRIJAVLJENO): posle prijave pravim IDN nalogom ACC-01 i ACC-06 vraćaju 403, a frontend to ispravno obrađuje.
- Uzrok je u skladu sa kodom M2 baseline-a (POTVRĐENO u kodu, ne izvršavanjem). Na M2 grani Team 21 čitač statusa naloga u Development-u je `FakeAccountStatusReader`, koji poznaje samo demo ID-jeve, a van Development-a je `DenyAllAccountStatusReader`. `Team21AccessSubjectProvider` zato pravi IDN nalog vidi kao neaktivan.
- Pravi čitači (`SessionAccountStatusReader`, `Team21CourseMembershipReader`, `Team21CourseAuthorization`) i M1 demo nastavnika (`8c5a9740`, `Team21DevelopmentTeacherSeed.cs`) postoje samo na M1 baseline-u.
- **Ne zaobilaziti autorizaciju.** Pozitivni end-to-end tok se proverava tek posle interne M1 + M2 integracije (§11, ručne provere). Do tada je NA ČEKANJU.
- **Stanje 2026-12-02:**
  - Host na zajedničkoj grani u svim okruženjima koristi prave čitače (POTVRĐENO u kodu).
  - Ručni pozitivni tok i dalje nije izvršen. Član 1 je dostavio ugovor o demo identitetima i konfiguraciji (`kt2-member2/HANDOFF.md` §6): `5555…` je samo blokiran nalog za negativne scenarije, a Student B i outsider se prave kao pravi nalozi kroz `POST /api/admin/accounts`. Implementacija demo-a (BL-DEP-01) i ručna provera su na čekanju.

## 7. Promene na `main`-u koje traže prilagođavanje

POTVRĐENO na `main`-u u INT-PREP-01/02. Git ih ne prijavljuje kao konflikt, ali build ne prolazi bez izmene. Proveriti ponovo na `d074e876`.

| Promena | Pogođeni Team 21 fajlovi | Ko menja |
|---|---|---|
| `Platform.Access.AspNet` → `Platform.Access.Middleware` | `Groups/GroupEndpoints.cs`, `Groups/MaterialEndpoints.cs` (Član 2); `Courses/CourseEndpoints.cs` (Član 1); `Team21AccessSubjectProvider.cs`, `Team21SessionAccessExtensions.cs` (Član 1) | po vlasništvu |
| `SessionCookie` u `Platform.Identity.Services.Sessions` | `GroupHttpSecurityTests.cs`, `AttachmentVisibilityHttpTests.cs` (Član 2); testovi sesije i pipeline-a (Član 1) | po vlasništvu |
| `Session.IsActiveAt(now, activityTimeout, mfaPendingTimeout)` | testovi i adapteri sesije | Član 1 |
| `AuthenticationLevel` → `AuthLevel` | proveriti posle spajanja | Član 1 |
| `ValidateOnBuild = true`; nova zavisnost `LaboratoryService` | ceo host u HTTP testovima | provera posle spajanja |

## 8. Spoljne zavisnosti: odobreni test double-ovi i preostale prave integracije

| Zavisnost | Stanje |
|---|---|
| AUT-05 / AUT-10 (prilozi) | tim nije dodeljen (potvrđeno u #320, komentar 7289483895); odobren test double po pojašnjenju asistenta i pravilima §2.5; u aplikaciji nema lažne implementacije |
| ACC-02 članstvo, IDN status, ACC-01 autorizacija | pravi adapteri Člana 1 (§6.2, §6.4); stanje 2026-12-02: host ih registruje u svim okruženjima; BL-M1-04 otvoren (ugovor `ICourseMembershipLookup` prihvaćen, implementacija prijavljena samo lokalno) |
| ACC-02 spisak studenata kursa (B5) | ne postoji; ACC-06 UI traži ID naloga |
| ACC-07 delegacija (`CanReview`) | čeka potvrdu ugovora (§6.3) |
| ASN-05 (B1, B2), LAB (B3) | ASN nije hostovan; adapter verifikovan samo na servisnom nivou (IN01–IN09). LAB vidljivost po grupi je pitanje tumačenja, ne potvrđen defekt. Mišljenje LAB vlasnika u #319 (komentar 7273215978) nije formalno odobrenje tumačenja ACC-06 |
| AUD (B8) | stanje 2026-12-02: uspešne izmene centralno i transakciono; odbijanja i vidljivost samo log (odobreno mapiranje #321/7357193135; centralni adapter Član 1 je implementirao lokalno, nije integrisan) |
| API za prava nad kursevima (B7), PostgreSQL u CI-u (B9) | otvoreno |

Detalji: [`kt2-member2/HANDOFF.md`](kt2-member2/HANDOFF.md).

## 9. Očekivani konflikti (SIMULIRANO 2026-12-01)

| Spajanje | Konflikti | Rešenje |
|---|---|---|
| PR #367 + PR #369 na M2 baseline | nema | izvršeno (§4.1) |
| M1 `1d7dacd3` + M2 baseline `19a80f43` | nema | — |
| M1 `1d7dacd3` + konsolidovana M2 isporuka | `docs/team-21/acc06-frontend/acc06-arhitektura.md`, `acc06-tok-podataka.md` | u M1 merge-u `1765d293` uklonjen je samo završni prazan red, a Milan je fajlove prepisao u PR #369; **uzeti Milanovu verziju** |
| (M1 + konsolidovana M2) + `main` `d074e876` | `backend/Platform.Api/Program.cs` | Član 1 |
| + M1-09 | dodatno `docs/components/audit/CONTRACTS.md` (simulirano ranije na `329c2465`) | Član 1, uz AUD |

Uz to dolaze izmene iz §7, koje Git ne prijavljuje kao konflikt.

## 10. Redosled integracije

```mermaid
flowchart TD
    A["1. Član 2: konsolidovana M2 isporuka<br/>(PR 367 + PR 369 + dokument modela)"]
    B["2. Odobrenje: push isporuke i<br/>status PR 367 / 369"]
    C["3. Član 1: završiti M1 i<br/>spojiti ili svesno odložiti M1-09"]
    D["4. Član 1: spojiti M2 isporuku u M1<br/>(--no-ff; acc06 dijagrami: Milanova verzija)"]
    E["5. Član 1: build i testovi Team 21,<br/>pozitivni end-to-end sa pravim nalogom"]
    F["6. Član 2: integraciona grana od main-a,<br/>spaja Team 21 baseline"]
    G["7. Član 1: Program.cs, AUD CONTRACTS.md;<br/>izmene iz sekcije 7 po vlasništvu"]
    H["8. Član 2: provera pre main-a<br/>(build, testovi, publish, ručne provere)"]
    I["9. Jedan PR ka main-u<br/>review drugog tima"]

    A --> B --> C --> D --> E --> F --> G --> H --> I
```

Pravila: bez force push-a, bez rebase-a deljenih grana, samo merge; nijedna izvorna grana se ne briše i nijedan PR se ne zatvara bez saglasnosti autora.

## 11. Build, testovi, publish i ručne provere

### 11.0 Stanje 2026-12-02

- **Zajednička osnova `71e54728`** (PRIJAVLJENO od Člana 1; Član 2 nije ponovio, TRX nije dostavljen; redovi se ne sabiraju):

  | Skup | Rezultat |
  |---|---|
  | Runner, po profilu | Course 12, Identity 2, Acc06 63, LeastPrivilegeAudit 4, DevelopmentMembership 1, GroupAudit 1, EnrollmentLock 21; svi bez pada i preskakanja |
  | Runner `All` (Windows) | **104/104** |
  | Host testovi | 36/36 |
  | Backend bez PostgreSQL konfiguracije | 542 prošlo, 0 palo, 81 očekivano preskočen |
  | Release build | 0 grešaka, 19 upozorenja |
  | Ranije pali `ValidatedTeacherReachesRealServiceAndSuppliesCreatedBy` | rešen |
  | Frontend | nije ponovo pokretan |

- **Poslednji izmereni M2 rezultati (istorijski, na `1357fef7`, izvršio Član 2):**

  | Skup | Rezultat |
  |---|---|
  | `Team21.Acc.Tests` sa PostgreSQL-om | 623 otkrivena, 618 prošlo, 1 palo (M1 `SessionCurrentActorHostIntegrationTests.ValidatedTeacherReachesRealServiceAndSuppliesCreatedBy`), 4 preskočena |
  | Najmanja prava, posebno | 4/4 |
  | Bez PostgreSQL-a | 541 prošlo, 1 palo, 81 preskočeno |
  | `Platform.Tests` Team 21 sa PostgreSQL-om | 64/64 |
  | Frontend | **638 prošlo** u 50 fajlova; build uspeo |
  | Negativne kontrole | 5/5 otkriveno |

  Detalji: [`kt2-member2/README.md`](kt2-member2/README.md).
- **I dalje NA ČEKANJU:** Linux runner i Team 21 izvršavanje u CI-u (BL-M1-09), `dotnet publish` i pokretanje iz čistog okruženja, ručne provere iz §11.2.

### 11.1 Izvršeno na konsolidovanoj M2 isporuci (POTVRĐENO 2026-12-01, istorijski)

| Provera | Rezultat |
|---|---|
| Frontend `npm test` | **428 prošlo** u 36 fajlova (359 iz baseline-a + 64 iz PR #367 + 5 iz PR #369) |
| Frontend `npm run build` | uspeo |
| Team 21 frontend testovi po fajlu | `CoursesPage` 27, `ArchiveCourseDialog` 11, `CourseCard` 12, `CourseForm` 11, `courseRules` 22, `courses` 13, `team21Http` 39, `useTeam21Action` 4, `Acc06` 15, `acc06` 26 |
| Backend build `Team21.Acc.slnx` (`--no-incremental`) i `Platform.Api` | uspeo; 8 postojećih upozorenja |
| `Team21.Acc.Tests` sa PostgreSQL-om 17.12 (privremeni kontejner, loopback) | **449 prošlo**, 0 palo; 0 zaostalih test baza |
| `Team21.Acc.Tests` bez PostgreSQL-a | **399 prošlo**, 50 preskočeno |
| Bezbednosni regresioni testovi | svi raniji frontend testovi postoje (provereno po nazivu); backend se nije menjao, pa je svih 449 isto |
| `dotnet publish` | **NA ČEKANJU** |

### 11.2 Ručne provere (NA ČEKANJU)

| Provera | Stanje |
|---|---|
| Pozitivni end-to-end (prijava nastavnika, kreiranje i arhiviranje kursa, grupe, vidljivost materijala za grupe A i B) | **NA ČEKANJU**; na M2 grani pravi IDN nalog dobija 403 (§6.4); izvršava se posle M1 + M2 integracije |
| Ručna provera tastaturom: dijalog za arhiviranje (fokus, `Tab`, `Escape`, vraćanje fokusa) i ACC-06 forme | **NA ČEKANJU**; postoje automatski testovi pristupačnosti dijaloga i forme (PR #367), ali nisu zamena za ručnu proveru |
| Log bez tajni, stack trace-a i tela zahteva | NA ČEKANJU |

Komande posle svakog spajanja:

```bash
dotnet build backend/SecurityLab.slnx -c Release
dotnet build backend/Team21.Acc.slnx --no-incremental
dotnet test backend/Team21.Acc.Tests/Team21.Acc.Tests.csproj
# PostgreSQL: kt2-member2/RUNBOOK.md §2 (privremeni kontejner) ili M1-10 skripta scripts/test-team21-postgres.ps1
cd frontend && npm ci && npm test && npm run build
dotnet publish backend/Platform.Api/Platform.Api.csproj -c Release -o <privremeni-direktorijum>
```

Posle spajanja broj testova ne sme biti manji od zbira jedinstvenih testova M1 i M2.

## 12. Završna kontrolna lista

| Stavka | Stanje |
|---|---|
| SOLID: Team 21 servisi zavise od interfejsa; adapteri drugih timova su u Integration sloju Člana 1; frontend API funkcije primaju `send: Send` | POTVRĐENO u kodu |
| SOLID: napomene iz §4.2 (`getInvalidField`, traženje dugmeta preko DOM-a) | nisu blokeri; predlog autoru |
| Result Pattern, M2 backend: očekivane greške su `Result`; tehnički otkaz čitača vidljivosti je `Error.Internal` (500); tehnički otkaz u `GroupService` je `Error.Unavailable` (503), a nepotvrđen commit 503 „could not be confirmed“; defekt i otkazivanje se propagiraju | POTVRĐENO testovima (`MaterialVisibilityDependencyFailureTests`, `GroupServiceDependencyFailureTests`, `GroupServiceTransactionTests`) |
| Result Pattern, Team 21 frontend: `Team21Result<T>` ugovor | POTVRĐENO testovima ugovora (`team21Http.test.ts`); odsustvo `throw` je dopunska, ne dovoljna provera |
| Result Pattern, ACC-01 domen (`Course.cs`) | OTVORENO (RP-BE, BL-M1-06), Član 1 |
| Result Pattern, M1 adapter članstva | OTVORENO (§6.2, BL-M1-04) |
| Granica izuzetaka u host-u (`AddProblemDetails`, `UseExceptionHandler`) | OTVORENO (BL-M1-07), Član 1; ne postoji na `71e54728`. Odluka Člana 1: ne uvoditi preventivno, nego prvo utvrditi konkretan obavezni zahtev i uskladiti izmenu host-a sa vlasnicima |
| Autentikacija i CSRF: bez `X-Test-User`, POST/DELETE sa CSRF tokenom, 401 → odjava | POTVRĐENO testovima |
| Zaštita od zastarelih podataka (T1, ACC-06 `fail`, `key`) | POTVRĐENO testovima |
| Upotreba AI alata | Član 2: `kt2-member2/AI_USAGE.md`; ostali članovi: NEPROVERENO |
| Lokalne tajne | nisu commit-ovane (`.env` je ignorisan; pretraga diff-a bez nalaza) |
| **Kriterijumi eliminacije iz zvaničnih pravila ispita** | **NA ČEKANJU.** Pravila nisu u repozitorijumu, a specifikacija ih ne sadrži. „Provera eliminacionih kriterijuma" u PR #367 (§13.6) je pretraga ključnih reči i ne zamenjuje ovu proveru |

## 13. Atribucija dokumenata u isporuci

| Fajl | Autor | Izvor |
|---|---|---|
| `docs/team-21/ACC-01-COURSE-MODEL.md` | donovina | `12a08a23`, kopija `702254ec` bez izmena |
| `docs/team-21/acc01-frontend/*` | aleksandarskopljak | PR #158 i PR #367 (`925c2261`); §17 u `PROJECT_COMPONENT.md` dodao Član 2 |
| `docs/team-21/acc06-frontend/*` | Migee12 | `e0dd8be8`, PR #369 (`202e533d`) |
| `docs/team-21/kt2-member2/*`, ovaj dokument | Član 2 | M2-10 i dalje |
