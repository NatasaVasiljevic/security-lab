# AUT-07 — Studentski prikaz, pregled i unos evaluator ključa

## Autor i obuhvat

Autor: Danilo Ferjuc

Grana: `feature/AUT-07-key-entry-ui`

Reviewer za KT2: Kovačević; zamena Cvetojević

Implementacija obuhvata React ekrane, API klijent, unos evaluator
ključa za nacrt, lokalni mock i frontend testove.

Backend autorizacija, čuvanje ključa, audit i promena stanja
laboratorije pripadaju odgovarajućim backend komponentama.

## Komponente i arhitektura

`LabVisibilitySection` omogućava unos ID-ja laboratorije i izbor
studentskog prikaza ili pregleda pre objave.

`StudentLabPage` proverava stanje prijave van mock režima i koristi
`LabView` za učitavanje studentskog sadržaja. Zadržan je i LAB-06
`StudentPrerequisites` za prikaz nedostajućih preduslova.

Obe komponente ponovo se kreiraju pri promeni laboratorije,
korisnika ili sesije. Njihovi React ključevi imaju različite prefikse,
čime se izbegava ponavljanje ključa među susednim komponentama.

`LabPreviewPage` proverava stanje prijave, učitava preview odgovor
i prikazuje traku „Pregled kao student“ i status laboratorije:
Nacrt, Objavljena ili Arhivirana.

Oba prikaza koriste `LabContent`, koji prikazuje samo javna polja.

`EvaluatorKeyForm` dostupan je nakon uspešnog preview odgovora
za laboratoriju u stanju Draft. Forma šalje novi komplet odgovora
i ne učitava postojeći evaluator ključ.

```mermaid
flowchart TD
    Section["LabVisibilitySection"] --> Student["StudentLabPage i LabView"]
    Section --> Preview["LabPreviewPage"]
    Student --> Content["LabContent"]
    Student --> Prerequisites["StudentPrerequisites — LAB-06"]
    Preview --> Content
    Preview --> Form["EvaluatorKeyForm"]
    Student --> Api["API klijent"]
    Preview --> Api
    Form --> Api
```

## API ugovori

| Namena | Metod i ruta | Uspešan odgovor |
| --- | --- | --- |
| Studentski prikaz | `GET /api/labs/{id}/student-view` | `StudentLabView` |
| Pregled | `GET /api/labs/{id}/preview` | `{ isPreview, state, view }` |
| Upis evaluator ključa | `PUT /api/labs/{id}/evaluator-key` | `204`, bez tela |

ID laboratorije kodira se pomoću `encodeURIComponent`.

Preview zadržava ceo odgovor: `state` određuje oznaku statusa
i dostupnost forme, a `view` sadrži javni sadržaj.

Telo PUT zahteva ima oblik:

```json
{
  "answers": [
    {
      "taskId": "task-1",
      "expectedAnswer": "Primer odgovora"
    }
  ]
}
```

Forma zahteva po jedan neprazan odgovor za svaki zadatak,
najviše 4096 karaktera po odgovoru. Server mora nezavisno
da proveri zahtev i dozvolu za upis.

API klijent koristi postojeći zajednički `apiRequest`,
sesijski mehanizam i CSRF zaštitu za zahteve koji menjaju podatke.

Očekivane greške prenose se kroz `ApiResult`.

| Status | Ponašanje frontenda |
| --- | --- |
| `401` | Odlazak na prijavu uz čuvanje povratne putanje |
| `403` ili `404` | Isti rezultat: „Laboratorija nije dostupna“ |
| `400` pri upisu | Fiksna poruka o neispravnom ključu |
| `409` pri upisu | Uklanjanje forme, zabrana daljeg unosa u trenutnom prikazu i ponovno učitavanje statusa |
| Ostale greške pri upisu | Fiksna poruka da čuvanje nije uspelo |

Greške upisa ne prosleđuju proizvoljne detalje servera
koji bi mogli da ponove poslati odgovor.

## Tok podataka i granica poverenja

```mermaid
flowchart TD
    subgraph Browser["Browser"]
        Public["Prikaz javnih polja"]
        Form["Privremeni unos odgovora"]
        Client["API klijent"]
        Form --> Client
    end
    subgraph Server["Server — granica autorizacije"]
        Policy["Sesija, članstvo i stanje"]
        Projection["Javna projekcija"]
        Key["Upis evaluator ključa"]
        Policy --> Projection
        Policy --> Key
    end
    Client -->|"GET javnog sadržaja ili PUT ključa"| Policy
    Projection -->|"Javni JSON"| Public
    Key -->|"204 ili bezbedna greška"| Client
```

Server je odgovoran za autorizaciju svake radnje.
Sakrivanje forme u browseru predstavlja dodatnu UI kontrolu.

Javni TypeScript tipovi nemaju polje `expectedAnswer`.
`LabContent` prikazuje pojedinačna javna polja; TypeScript tipovi
sami ne uklanjaju dodatna polja iz primljenog JSON-a.
Backend mora da obezbedi da tajni odgovori nisu deo javne projekcije.

Forma koristi samo PUT za evaluator ključ. Ne postoji učitavanje
postojećeg ključa iz forme.

Uneti odgovori čuvaju se u stanju komponente i ne upisuju se
u URL, localStorage ili sessionStorage.

Posle uspešnog čuvanja polja se prazne. Prazne se i pri odgovorima
401, 403, 404 i 409. Zatvaranje forme ili promena laboratorije,
korisnika odnosno sesije uklanja prethodni unos.

Komponente zanemaruju zakasnele rezultate nakon uklanjanja
sa ekrana. Dok upis traje, fieldset je onemogućen,
a dodatna provera sprečava duplo slanje zahteva.

## Identitet i režimi rada

Razvojni birač i zaglavlje `X-Stub-User` koriste se samo kada važi:

```ts
import.meta.env.DEV && import.meta.env.MODE === 'mock'
```

U ostalim režimima identitet određuje stvarna sesija.
Studentski i preview ekran čekaju proveru prijave i
ne učitavaju laboratoriju kada prijavljeni korisnik ne postoji.

Pravo na nastavnički preview i upis ključa proverava server.
Frontend ne zaključuje članstvo na kursu na osnovu razvojnog birača
ili podataka poput adrese elektronske pošte.

## Pokretanje

Komande se pokreću iz korena repozitorijuma.

Mock režim:

```bash
npm --prefix frontend run dev:mock
```

Rad sa stvarnim backendom:

```bash
npm --prefix frontend run dev
```

Za drugi režim potrebni su pokrenut backend, odgovarajući Vite
proxy i usklađeni podaci za prijavu i članstvo na kursu.

## Lokalni mock

Handler je u `frontend/src/labs/mock.ts`.

| Scenario | ID laboratorije |
| --- | --- |
| Objavljena laboratorija | `44444444-4444-4444-4444-444444444444` |
| Nacrt laboratorije | `55555555-5555-5555-5555-555555555555` |
| Nepostojeća laboratorija | `99999999-9999-9999-9999-999999999999` |

Nastavnik može da pregleda nacrt i upiše ključ.
Student i korisnik van kursa ne dobijaju nastavnički preview.
Studentski prikaz dostupan je za objavljenu laboratoriju
nastavniku i studentu kursa.

Mock proverava potpunost ključa, nepoznate i ponovljene zadatke,
prazne odgovore i ograničenje dužine.

Pamti samo da laboratorija ima potpun ključ, bez čuvanja
samih odgovora. GET zahtev za evaluator ključ nije podržan.

`setMockLabState` služi testovima za simulaciju objave i arhiviranja.
Ne predstavlja HTTP endpoint za objavu.

Stanje mocka je u memoriji i resetuje se ponovnim učitavanjem
modula ili pozivom `resetLabMock` u testovima.

## Automatske provere

| Fajl | Obuhvat |
| --- | --- |
| `api.test.ts` | Zaglavlja, API ugovori, kodiranje ID-ja, statusi i bezbedne poruke |
| `LabPages.test.tsx` | Javni sadržaj, izostavljanje dodatnih odgovora iz prikaza, pristup, statusi i zajednički prikaz LAB-06 preduslova uz prijavljenu sesiju |
| `EvaluatorKeyForm.test.tsx` | Prazna forma, PUT, validacija, brisanje unosa i sprečavanje duplog slanja |
| `LabFlow.test.tsx` | Povezani ekrani sa mock API-jem, simulirana objava i arhiviranje |

Pokretanje provera modula:

```bash
npm --prefix frontend test -- src/labs
```

Cela frontend test kolekcija:

```bash
npm --prefix frontend test
```

TypeScript provera i produkcijski build:

```bash
npm --prefix frontend run build
```

Lokalno je 2.12.2026, nakon spajanja `origin/main` i rešavanja
konflikata uz očuvanje LAB-06 prikaza, potvrđeno:

- cela frontend kolekcija: 428 uspešnih testova u 40 fajlova;
- nakon ispravke ponovljenih React ključeva, ponovljena provera
  modula: 55 uspešnih testova u 4 fajla, bez tih upozorenja;
- uspešna TypeScript provera i produkcijski build;
- `git diff --cached --check origin/main` bez prijavljenih problema.

Za commit `8f7607430e66a1eb5f744c58a60067e47fd42e4c` na PR-u #358
uspešne su sve tri CI provere: frontend, backend i REV-05 domain and
persistence. Rezultat se odnosi na taj commit.

Prethodna provera od 30.11.2026. imala je 353 frontend testa,
odnosno 54 testa modula. Gornji brojevi uključuju kasnije promene
iz glavne grane i novi regresioni test za LAB-06.

## Ručna provera u mock režimu

Provereni su:

- nastavnički preview nacrta sa oznakom „Nacrt“;
- otvaranje prazne forme za oba zadatka;
- čuvanje ključa, poruka o uspehu i pražnjenje polja;
- odbijen studentski pristup preview prikazu;
- studentski prikaz objavljene laboratorije bez forme za ključ;
- nastavnički preview objavljene laboratorije sa oznakom
  „Objavljena“, bez dugmeta za unos ključa.

## Ručna provera sa stvarnim backendom — 2.12.2026.

Frontend je pokrenut sa `npm --prefix frontend run dev`, bez mock
režima, uz lokalni API i PostgreSQL za Identity i Audit.
Audit migracije i ograničeni runtime nalog pripremljeni su prema
[uputstvu za razvoj](../../DEVELOPMENT.md#local-audit-database-required-by-identity-login).
Lozinke i konekcije ostaju u ignorisanom lokalnom `.env` fajlu.

Uspešno je provereno kroz prijavu nalogom `student@example.com`:

| Provera | Rezultat |
| --- | --- |
| Studentski prikaz objavljene laboratorije `44444444-4444-4444-4444-444444444444` | Prikazani naslov, cilj i oba zadatka; nema forme za evaluator ključ |
| LAB-06 preduslovi iste laboratorije | Prikazana poruka da nema preduslova koje treba prvo završiti |
| Studentski prikaz nacrta `55555555-5555-5555-5555-555555555555` | „Laboratorija nije dostupna“, bez javnog sadržaja nacrta i bez forme za ključ; preduslovi nisu dostupni |
| Pregled pre objave istog nacrta studentskim nalogom | „Laboratorija nije dostupna“, bez sadržaja nacrta i bez forme za ključ |

U probi od 2.12.2026. prijava nalogom `teacher@example.com`
zaustavljala se na „MFA setup required“, a tadašnji ekran nije imao
postupak za MFA upis. Nastavnička sesija u toj probi nije uspostavljena.
Uz to, nalog nastavnika sa ID-jem `4444…` nije bio član demo kursa,
dok je razvojno članstvo koristilo ID `1111…` (razvojni admin nalog).

**Status: rešeno.** PR #428 dodao je `teacher@example.com` kao
nastavnika demo kursa, uz očuvano članstvo za `1111…`. Nakon sync-a
sa main-om, 4.12.2026. završen je MFA upis kroz postojeći Identity
ekran i potvrđena stvarna nastavnička prijava, preview i PUT 204.
Detaljni rezultati su u odeljku „Provera nakon spajanja main-a“.
Dokumentovani API postupak za MFA ostaje dostupan u
[uputstvu za MFA](../../DEVELOPMENT.md#mfa-for-adminexamplecom-and-teacherexamplecom-us-19).

U ovom lokalnom pokretanju LabVisibility koristi skladište u memoriji,
jer `ConnectionStrings:LabVisibility` nije postavljen. Uspešne
studentske provere zato nisu dokaz PostgreSQL čuvanja evaluator ključa.

## Zavisnosti i preostala integracija

U granu je merge commitom `c223a223` uključen `main` na commitu
`3eafb467`. Obuhvaćene su backend zavisnosti #318 (ACC članstvo),
#346 (HTTP upis ključa), #371 (premeštanje `LabCaller`), #417
(zajednički Result tip), #428 (demo nastavnik), #443 (rezultat
skladišta i zaključavanje reda pri upisu ključa) i #457 (domenski Result).

Pozitivni nastavnički tok kroz stvarnu sesiju potvrđen je 4.12.2026.
Nastavnička prijava i unos ključa više nisu otvorena blokada ovog
frontenda. Rezultati ove probe opisani su ispod. Nakon Dušanovog
odobrenja i prolaska sva tri PR CI check-a, #358 je spojen u `main`
merge commitom `39c9a207` (4.12.2026).

Za zajedničku završnu probu ostaje da tim potvrdi:

- čuvanje ključa unetog kroz frontend u PostgreSQL-u i odgovarajući
  audit zapis bez tajnih odgovora;
- paralelnu objavu i upis ključa nad PostgreSQL-om;
- integraciju preostalih backend refaktora uz očuvan HTTP ugovor;
- scenario objave/arhiviranja i dogovorenu granicu AUT-01/REV i EVAL
  integracija;
- ponovljiv demo iz čistog klona konačnog `main`-a.

Mock tok sa `setMockLabState` potvrđuje ponašanje frontenda pri
simuliranoj promeni stanja. Helper nije backend poziv za objavu.
Stvarni izvor objave i EVAL potrošač prate se u zajedničkoj
dokumentaciji i dogovoru sa susednim timovima.

Popravka upisa pri konkurentnoj objavi iz #443 uključena je u ovu
granu. Ova ručna proba u memoriji nije dokaz PostgreSQL zaključavanja
niti paralelnog scenarija T27. Odluke i preostale provere za T27 i pad
audita prate se u [modelu pretnji](threat-model.md).

Ranije provere od 8.11. i 2.12.2026. predstavljaju istorijske rezultate.
Za aktuelni nastavnički tok merodavna je provera od 4.12.2026.

## Dopuna — provera oblika API odgovora, 3.12.2026.

Commit `641a53e4` dodaje proveru oblika uspešnih odgovora za
studentski prikaz i nastavnički preview pre prosleđivanja komponentama.

Proveravaju se obavezna tekstualna polja laboratorije, niz zadataka,
tekstualna polja zadataka, konačan broj za redosled i niz tekstualnih
opcija. Preview dodatno proverava boolean `isPreview` i stanje
`Draft`, `Published` ili `Archived`. Prazni nizovi su dozvoljeni.

Neispravan oblik, poput `tasks: null`, vraća `ApiResult` sa kodom
`invalid_response` i fiksnom porukom:
„Server je vratio neočekivan odgovor.“

Za ovu lokalnu grešku obrade koristi se `status: 0`; to nije HTTP
status koji vraća server. Neispravan sadržaj ne prosleđuje se
prikazu laboratorije niti formi za evaluator ključ.

Dodatna polja su dozvoljena radi kompatibilnosti sa proširenjima
odgovora. Provera ih ne uklanja i ne zamenjuje serversku javnu
projekciju, autorizaciju ili poslovnu validaciju.

Pre ispravke testovi su reprodukovali rušenje prikaza sa
`TypeError: lab.tasks is not iterable` za `tasks: null`.
To nije dokaz da stvarni backend vraća takav odgovor.

Dodato je 26 testova koji proveravaju prihvatanje ispravnih podataka,
odbijanje neispravnih odgovora i kontrolisanu poruku na oba ekrana.

Na lokalnom Windows okruženju potvrđeno je:

- `npm --prefix frontend test -- src/labs`: 81 uspešan test u 4 fajla;
- `npm --prefix frontend test`: 454 uspešna testa u 40 fajlova;
- `npm --prefix frontend run build`: uspešna TypeScript provera
  i produkcijski build.

Rezultati ove dopune odnose se na granu pre naknadnog merge-a.
Novije provere zabeležene su u sledećem odeljku.

## Provera nakon spajanja main-a — 4.12.2026.

Provere su izvršene na Windows okruženju, na merge commitu
`c223a223`, koji uključuje `origin/main` na commitu `3eafb467`.
Frontend zavisnosti usklađene su pomoću
`npm --prefix frontend ci --no-audit --no-fund`.

### Automatski rezultati

- `npm --prefix frontend test`: 787 uspešnih testova u 60 fajlova,
  uključujući 81 test iz `src/labs`.
- `npm --prefix frontend run build`: uspešna TypeScript provera
  i produkcijski build.
- Backend testovi pokrenuti komandom `dotnet test backend/Platform.Tests/Platform.Tests.csproj --filter "FullyQualifiedName~LabVisibility|FullyQualifiedName~LabPreview"`:
  255 uspešnih testova, 0 neuspešnih, 19 preskočenih; ukupno 274.
- Backend build je uspeo sa 9 upozorenja o zastarelim tipovima
  metapodataka u testovima.

PostgreSQL testovi preskočeni su jer `LABVISIBILITY_TEST_POSTGRES`
nije podešen. Nisu uračunati u uspešno izvršene testove.

### Ručna provera kroz stvarne sesije

API je pokrenut na `http://localhost:5080`, a frontend na
`http://127.0.0.1:5173` pomoću `npm --prefix frontend run dev`,
bez mock režima. Identity baza bila je dostupna i migracije ažurne.

| Provera | Rezultat |
| --- | --- |
| Prijava `teacher@example.com` i obavezni MFA | MFA upisan kroz postojeći Identity ekran i authenticator aplikaciju; nastavnik uspešno prijavljen |
| Nastavnički preview nacrta `55555555-5555-5555-5555-555555555555` | Prikazani sadržaj, status Nacrt i dugme za unos evaluator ključa |
| Otvaranje forme za ključ | Polje prazno; postojeći ključ nije prikazan |
| Čuvanje kroz formu | U Network panelu potvrđeni PUT i 204 No Content; prikazana poruka „Ključ je sačuvan. Polja su obrisana.“; polje ponovo prazno |
| Nastavnički preview objavljene laboratorije `44444444-4444-4444-4444-444444444444` | Status Objavljena i javni sadržaj, bez dugmeta i forme za unos ključa |
| Preview nacrta kroz prijavu `student@example.com` | „Laboratorija nije dostupna“, bez sadržaja nacrta i forme za ključ |
| Studentski prikaz objavljene laboratorije | Javni naslov, cilj i zadaci bez forme za ključ; LAB-06 prikazuje da nema preduslova koje treba prvo završiti |

### Granice ove probe

Startup log potvrđuje da LabVisibility koristi memoriju, jer
`ConnectionStrings:LabVisibility` nije postavljen. Uspešan PUT i
pražnjenje forme potvrđuju frontend tok sa stvarnim API-jem i sesijom;
ne potvrđuju trajno čuvanje ključa u PostgreSQL-u.

U ovoj probi nije nezavisno proveren odgovarajući audit zapis.
PostgreSQL, audit i paralelni T27 scenario ostaju zajedničke provere
prema planu tima. MFA tajni ključ, jednokratni kodovi, lozinke i
sesijski tokeni nisu deo dokumentacije.