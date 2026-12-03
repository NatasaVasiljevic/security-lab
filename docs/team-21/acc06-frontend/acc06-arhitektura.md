# ACC-06 — Dijagram arhitekture

Dijagram prikazuje ACC-06 frontend i njegove veze sa zajedničkim mehanizmima
autentifikacije, HTTP transporta i upravljanja zahtevima.

```mermaid
flowchart TD
    subgraph UI["React frontend"]
        App["App.tsx"]
        Acc06["Acc06.tsx i Workspace"]
        Groups["GroupManagement.tsx"]
        Materials["StudentMaterials.tsx"]

        App --> Acc06
        Acc06 -->|"Izabrani kurs i status arhiviranja"| Groups
        Acc06 -->|"Izabrani kurs"| Materials
    end

    subgraph Clients["API klijenti"]
        CoursesApi["api/courses.ts"]
        Acc06Api["api/acc06.ts"]
        Http["api/team21Http.ts"]

        CoursesApi --> Http
        Acc06Api --> Http
    end

    Action["useTeam21Action"]
    Auth["AuthContext i zajednički autentifikacioni transport"]
    Backend["Postojeći backend API"]

    Acc06 -->|"Lista dostupnih kurseva"| CoursesApi
    Groups -->|"Grupe i članovi"| Acc06Api
    Materials -->|"Reference materijala i provera pristupa"| Acc06Api

    Acc06 -.->|"Upravljanje zahtevima"| Action
    Groups -.->|"Upravljanje zahtevima"| Action
    Materials -.->|"Upravljanje zahtevima"| Action

    Auth -->|"Sesija i funkcija request"| Acc06
    Http -->|"Poziv prosleđene funkcije request"| Auth
    Auth -->|"HTTP sa sesijskim kolačićem i CSRF zaštitom"| Backend
    Backend -->|"HTTP odgovor"| Auth
```

Početna strana prikazuje ACC-06 unutar postojećeg `AuthProvider`-a. Radni
prostor učitava kurseve tek kada postoji prijavljeni korisnik.

## Odgovornosti

| Deo | Odgovornost |
|---|---|
| `Acc06.tsx` | Provera stanja sesije i prikaz radnog prostora prijavljenog korisnika |
| `Workspace` | Učitavanje dostupnih kurseva i izbor kursa |
| `GroupManagement.tsx` | Pregled i kreiranje grupa, pregled članova, dodavanje i uklanjanje člana |
| `StudentMaterials.tsx` | Prikaz dozvoljenih referenci materijala i provera pristupa referenci |
| `api/acc06.ts` | ACC-06 putanje, API funkcije, katalog bezbednih poruka i provera formata ID-ja naloga |
| `api/courses.ts` | Postojeći ACC-01 klijent za učitavanje kurseva |
| `team21Http.ts` | Zajednički HTTP transport i pretvaranje odgovora i tehničkih grešaka u `Team21Result<T>` |
| `useTeam21Action` | Jedan aktivan zahtev po panelu, prekid pri demontaži komponente i odbacivanje zakasnelih odgovora |
| `AuthContext` i autentifikacioni transport | Identitet iz sesije, slanje sesijskog kolačića i CSRF zaštita zahteva koji menjaju podatke |

API funkcije vraćaju `Team21Result<T>`: uspeh sa podacima ili neuspeh sa
bezbednom porukom. ACC-06 komponente ne koriste `throw` za očekivane greške.
Sirov tekst nepoznate serverske greške ne prikazuje se korisniku.

## Bezbednosne granice

- Identitet dolazi iz stvarne sesije. Nema izbora demo korisnika ni zaglavlja `X-Test-User`.
- Kursevi dolaze sa servera preko ACC-01 API klijenta.
- POST i DELETE zahtevi koriste CSRF zaštitu zajedničkog autentifikacionog transporta.
- Server za izmene prvo proverava CSRF, zatim potvrđuje Team 21 sesiju pre
  centralnog Access-a. Servisi dodatno proveravaju kurs, grupu i članstvo.
- Arhiviran kurs ili grupa ograničavaju mogućnost izmena u interfejsu; server ponovo proverava dozvole.
- Gubitak pristupa uklanja zaštićene podatke iz odgovarajućeg prikaza.
- Promena korisnika ili kursa ponovo kreira odgovarajuće komponente i odbacuje odgovore prethodnog konteksta.

## Granice trenutne implementacije

Student se dodaje unosom ID-ja naloga jer API za spisak aktivnih studenata
kursa nije dostupan. Server proverava da li je nalog aktivan student kursa.

Materijali su predstavljeni samo referencama: vrstom i ID-jem. Provera
pristupa referenci ne otvara niti preuzima sadržaj. Sadržaj obezbeđuju
vlasnički moduli.

Upravljanje publikom materijala nije dostupno kroz postojeći ACC-06 API.
Dijagram ne predstavlja tu funkcionalnost niti završenu integraciju
stvarnog sadržaja priloga.

## Autorstvo

Originalnu strukturu ACC-06 komponenti i početne dijagrame izradio je
Milan Žilić (`Migee12`, PR #84). Naknadna unapređenja sesije, CSRF zaštite,
Result pattern-a, transporta i upravljanja zahtevima uradio je Član 2.
Ovaj dokument usklađuje prikaz arhitekture sa tim unapređenjima.
