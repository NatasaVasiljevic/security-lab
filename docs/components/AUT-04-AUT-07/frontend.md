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
`LabView` za učitavanje studentskog sadržaja.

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
| `LabPages.test.tsx` | Javni sadržaj, izostavljanje dodatnih odgovora iz prikaza, pristup i statusi |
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

Lokalno je 30.11.2026. potvrđeno:

- 54 uspešna testa modula u 4 fajla;
- 353 uspešna frontend testa u 34 fajla;
- uspešan produkcijski build nakon ispravke UTF-8 kodiranja fajla.

## Ručna provera u mock režimu

Provereni su:

- nastavnički preview nacrta sa oznakom „Nacrt“;
- otvaranje prazne forme za oba zadatka;
- čuvanje ključa, poruka o uspehu i pražnjenje polja;
- odbijen studentski pristup preview prikazu;
- studentski prikaz objavljene laboratorije bez forme za ključ;
- nastavnički preview objavljene laboratorije sa oznakom
  „Objavljena“, bez dugmeta za unos ključa.

## Zavisnosti i preostala integracija

Mock provere ne potvrđuju rad sa stvarnom bazom, backend auditom,
CSRF mehanizmom i stvarnim sesijama.

Za završnu KT2 integracionu probu potrebno je potvrditi:

- dostupnost PUT endpointa za evaluator ključ;
- usklađenost demo nastavnika i članstva na kursu;
- upis nacrta kroz stvarnu prijavljenu nastavničku sesiju;
- odbijanje studenta i korisnika van kursa;
- odbijanje upisa nakon objave ili arhiviranja;
- javni prikaz bez evaluator odgovora i audit bez tajnih vrednosti.

Povezani test sa `setMockLabState` simulira promenu stanja.
Stvarna objava mora doći kroz odgovarajući backend tok.

Ranija KT1 integraciona provera od 8.11.2026. potvrdila je
studentski prikaz kroz stvarnu prijavu. Tada je nastavnički
preview bio blokiran nepoklapanjem demo identiteta i članstva.
Taj istorijski rezultat nije potvrda nove KT2 forme za upis ključa.

Ako backend nije pokrenut, ostali delovi početne stranice mogu
prijavljivati Vite proxy greške za autentikaciju, kurseve i pretragu.
To ograničava proveru tih tokova iako lokalni mock ovog modula radi.