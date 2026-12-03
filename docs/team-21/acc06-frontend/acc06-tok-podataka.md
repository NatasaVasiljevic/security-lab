# ACC-06 — Dijagram toka podataka

Dijagram prikazuje tok podataka između prijavljenog korisnika,
ACC-06 frontenda i postojećeg backend API-ja.

Backend je prikazan kao spoljni sistem u odnosu na frontend.
Njegova interna skladišta podataka nisu deo ovog dijagrama.

```mermaid
flowchart TD
    User["Prijavljeni korisnik"]
    Backend["Postojeći backend API"]

    subgraph Frontend["ACC-06 frontend"]
        Courses(["1. Izbor dostupnog kursa"])
        Groups(["2. Upravljanje grupama i članovima"])
        Materials(["3. Pregled referenci materijala"])
        Transport(["4. Zajednički transport i Result obrada"])
    end

    User -->|"Izbor kursa"| Courses
    Courses -->|"Lista dostupnih kurseva"| User
    Courses -->|"Zahtev za dostupne kurseve"| Transport
    Transport -->|"Lista kurseva ili bezbedna greška"| Courses

    Courses -->|"ID kursa i status arhiviranja"| Groups
    Courses -->|"ID kursa"| Materials

    User -->|"Naziv grupe, izbor grupe ili ID naloga člana"| Groups
    Groups -->|"Grupe, članovi i status operacije"| User
    Groups -->|"Zahtev za grupe ili članove"| Transport
    Transport -->|"Podaci ili bezbedna greška"| Groups

    User -->|"Zahtev za listu ili izabrana referenca"| Materials
    Materials -->|"Dozvoljene reference i rezultat provere pristupa"| User
    Materials -->|"Zahtev za listu ili proveru reference"| Transport
    Transport -->|"Reference ili bezbedna greška"| Materials

    Transport -->|"HTTP zahtev sa sesijskim kolačićem i CSRF tokenom za izmene"| Backend
    Backend -->|"HTTP status i odgovor"| Transport
```

## Tokovi podataka

| Operacija | Podaci zahteva | Rezultat |
|---|---|---|
| Učitavanje kurseva | GET zahtev kroz ACC-01 klijent | Kursevi dostupni prijavljenom korisniku |
| Učitavanje grupa | ID kursa | Lista grupa |
| Kreiranje grupe | ID kursa i naziv grupe | Kreirana grupa ili greška |
| Učitavanje članova | ID kursa i grupe | Lista članova sa ID-jevima naloga |
| Dodavanje člana | ID kursa, grupe i naloga studenta | Dodat član ili greška |
| Uklanjanje člana | ID kursa, grupe i naloga studenta | Potvrda uklanjanja ili greška |
| Učitavanje materijala | ID kursa | Lista dozvoljenih referenci: vrsta i ID |
| Provera pristupa materijalu | Vrsta i ID materijala | Dozvoljena referenca ili greška |

## Identitet i obrada odgovora

Identitet aktera dolazi iz sesije, a ne iz izbora korisnika u ACC-06 panelu.
ID naloga u zahtevu za dodavanje člana označava studenta koji se dodaje,
a ne identitet osobe koja šalje zahtev.

Pozivi prolaze kroz ACC-06 ili ACC-01 API klijent, zajednički `team21Http`
i `AuthContext.request`. Autentifikacioni transport obezbeđuje sesijski
kolačić i CSRF token za POST i DELETE zahteve. Backend prvo proverava CSRF
za izmene, zatim potvrđuje sesiju pre centralnog Access-a. Poslovni servis
proverava pravila za konkretan kurs, grupu ili materijal.

Odgovori se pretvaraju u `Team21Result<T>`. Interfejs dobija podatke ili
bezbednu poruku iz kataloga; ne prikazuje nepoznat sirov tekst serverske greške.

## Promena pristupa i konteksta

- Server konačno odlučuje koje grupe, članovi i reference mogu da budu dostupni korisniku.
- Posle 401, 403 ili dvosmislenog 404 odgovarajući panel uklanja zaštićene podatke.
- Poznati odgovor da je član već uklonjen uklanja tog člana iz prikaza, bez brisanja cele liste grupa.
- Posle 404 pri proveri jedne reference briše se cela lista materijala, jer razlog odbijanja nije poznat.
- Promena korisnika ili izabranog kursa uklanja prethodni kontekst prikaza.
- Prekinuti i zakasneli odgovori ne smeju ponovo da upišu podatke prethodnog konteksta.
- Zajednički hook sprečava istovremeno pokretanje više zahteva u istom panelu.

## Granice prikaza

ACC-06 prikazuje reference materijala, a ne njihov sadržaj.
Dozvoljen pristup referenci ne predstavlja potvrdu da je završena
integracija isporuke sadržaja iz ASN, LAB ili AUT modula.

API za spisak aktivnih studenata kursa i API za upravljanje publikom
materijala trenutno nisu dostupni. Dijagram ne podrazumeva njihovo postojanje.

## Autorstvo

Početni ACC-06 frontend i dijagrame izradio je Milan Žilić (`Migee12`, PR #84).
Sesijsku autentifikaciju, CSRF zaštitu, Result pattern i dodatne bezbednosne
mehanizme naknadno je unapredio Član 2. Dijagram je usklađen sa trenutnim tokom.
