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

Pokušaj prijave nalogom `teacher@example.com` prikazuje
„MFA setup required“. MFA upis nije dostupan kroz taj ekran.
Dokumentovani API postupak za upis opisan je u
[uputstvu za MFA](../../DEVELOPMENT.md#mfa-for-adminexamplecom-and-teacherexamplecom-us-19).
Ovaj pokušaj nije uspostavio nastavničku sesiju.

Dodatno je provereno nepoklapanje demo podataka:

- `DevelopmentAccountSeeder` daje nalogu `teacher@example.com`
  ID `44444444-4444-4444-4444-444444444444`;
- `LabVisibilityDemoSeed.TeacherId` i razvojno članstvo demo kursa
  u `Program.cs` koriste nastavnika
  `11111111-1111-1111-1111-111111111111`;
- taj drugi ID pripada razvojnom nalogu `admin@example.com`.

Potrebno je uskladiti demo nastavnika i njegovo članstvo i obezbediti
MFA upis pre nastavka pozitivne nastavničke provere.

U ovom lokalnom pokretanju LabVisibility koristi skladište u memoriji,
jer `ConnectionStrings:LabVisibility` nije postavljen. Uspešne
studentske provere zato nisu dokaz PostgreSQL čuvanja evaluator ključa.

## Zavisnosti i preostala integracija

Backend zavisnosti #318 (ACC članstvo), #346 (HTTP upis ključa)
i #371 (premeštanje `LabCaller`) spojene su u `main` i uključene
u frontend granu. Endpoint više nije čekajuća draft zavisnost.

Za završnu KT2 integracionu probu još treba potvrditi:

- nastavnički preview i upis nacrta kroz stvarnu nastavničku sesiju,
  uključujući CSRF zaštitu i pražnjenje polja nakon uspešnog PUT-a;
- stvarni upis ključa u PostgreSQL i audit bez tajnih odgovora;
- odbijanje direktnog upisa od studenta i korisnika van kursa;
- odbijanje upisa nakon objave ili arhiviranja;
- zajednički scenario stvarne objave i arhiviranja kroz backend.

Mock tok sa `setMockLabState` potvrđuje ponašanje frontenda pri
simuliranoj promeni stanja. Izvor stvarne objave ostaje zavisnost
AUT-01/REV; mock helper nije backend poziv za objavu.

Preostala backend ograničenja T27 (konkurentna objava i upis ključa)
i ponašanje pri neuspehu obaveznog audita prate se u
[modelu pretnji](threat-model.md). Ovaj frontend PR ih ne rešava.

U lokalnom pokretanju zabeleženi su i nedostajuća Membership
konekcija i neuspešan Team21 demo seed zbog nepodešene konekcije
za kurseve. Greške drugih ekrana, poput revizija i pretrage, zahtevaju
zasebnu proveru; nisu dokaz neuspeha ovog studentskog prikaza.

PR #358 ostaje draft dok pozitivna nastavnička integraciona provera
ne bude izvršena i dokumentovana.

Ranija KT1 integraciona provera od 8.11.2026. potvrdila je
studentski prikaz kroz stvarnu prijavu, uz blokiran nastavnički
preview zbog demo identiteta i članstva. Ni taj istorijski rezultat
ni aktuelne studentske provere nisu potvrda KT2 upisa ključa.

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

Rezultati se odnose na frontend granu sa ovom izmenom. Ne predstavljaju
potvrdu integracije sa naknadnim izmenama na main-u, stvarne nastavničke
prijave niti čuvanja ključa u PostgreSQL-u. Završna integraciona proba
ostaje potrebna prema dogovorenom planu tima.