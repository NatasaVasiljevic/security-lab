
# ACC-01 | Data Flow Diagram (DFD)

Dijagram prikazuje tok podataka ACC-01 frontenda nakon
završnog KT2 usklađivanja.

Obuhvata autentifikaciju korisnika, učitavanje kurseva,
pregled detalja, kreiranje, arhiviranje, obradu odgovora
i osvježavanje podataka.

Posebno je označena granica povjerenja između klijenta
i servera.

```mermaid
flowchart LR
    U([Korisnik])

    subgraph CLIENT["Granica povjerenja: browser - nepouzdan klijent"]
        direction TB

        P1["1. CoursesPage / CoursesWorkspace"]
        AUTH["AuthContext<br/>Provjera sesije"]

        P2["2. CourseForm<br/>Unos podataka"]
        P3["3. courseRules.ts<br/>Validacija i normalizacija"]

        P4["4. ArchiveCourseDialog<br/>Potvrda arhiviranja"]

        P5["5. useTeam21Action<br/>Koordinacija zahtjeva"]
        P6["6. api/courses.ts<br/>API operacije"]
        P7["7. team21Http.ts<br/>Obrada HTTP komunikacije"]

        REQUEST["AuthContext.request"]
        FETCH["apiFetch"]
        CSRF["csrfFetch<br/>CSRF zastita"]

        P8["8. Team21Result<br/>Obrada rezultata"]

        D1[("D1: React state<br/>Serverski podaci i UI stanje")]

        P9["9. Prikaz rezultata<br/>CourseList / CourseCard"]
        ERROR["Kontrolisana poruka greske"]

        P1 -->|Provjera identiteta| AUTH

        P1 -->|Lista ili detalji| P5
        P1 -->|Kreiranje kursa| P2
        P1 -->|Arhiviranje kursa| P4

        P2 -->|Unijeti podaci| P3
        P3 -->|Validan unos| P5
        P3 -->|Neispravan unos| ERROR

        P4 -->|Potvrda| P5
        P4 -->|Otkazivanje bez zahtjeva| P1

        P5 --> P6
        P6 --> P7

        AUTH --> REQUEST
        P7 -->|Send apstrakcija| REQUEST

        REQUEST -->|GET| FETCH
        REQUEST -->|POST| CSRF

        P7 -->|Rezultat operacije| P8

        P8 -->|Uspjesno citanje| D1
        P8 -->|Uspjesna izmjena - GET liste| P5
        P8 -->|Odbijena ili zastarjela izmjena - GET po potrebi| P5
        P8 -->|Gubitak pristupa - uklanjanje podataka| D1
        P8 -->|Neuspjesan zahtjev| ERROR

        D1 -->|Trenutno dostupni podaci| P9
        ERROR --> P9
    end

    subgraph SERVER["Granica povjerenja: server - ASP.NET Core"]
        direction TB

        S1["10. Autentifikacija<br/>Provjera identiteta"]
        S2["11. Autorizacija<br/>Provjera dozvola i pristupa"]
        S3["12. CSRF provjera<br/>Za zahtjeve koji mijenjaju stanje"]
        S4["13. Serverska validacija"]
        S5["14. ACC-01 API<br/>Obrada operacije"]
        S6["15. Course application service"]
        S7["16. CoursesDbContext"]

        S1 -->|Validan identitet| S2
        S2 -->|Dozvoljen GET| S5
        S2 -->|Dozvoljen POST| S3
        S3 -->|Validan CSRF token| S4
        S4 -->|Validan zahtjev| S5

        S5 --> S6
        S6 --> S7
    end

    D2[("D2: PostgreSQL<br/>Trajno cuvanje kurseva")]

    U -->|Interakcija| P1

    FETCH -->|"GET /api/courses<br/>GET /api/courses/{id}"| S1

    CSRF -->|"POST /api/courses<br/>POST /api/courses/{id}/archive<br/>X-CSRF-TOKEN"| S1

    S1 -->|401| P7
    S2 -->|403| P7
    S3 -->|Odbijen zahtjev| P7
    S4 -->|Validaciona greska| P7

    S7 -->|SELECT / INSERT / UPDATE| D2
    D2 -->|Podaci i rezultat| S7

    S7 -->|Rezultat| S6

    S6 -->|"200 / 201 / 204"| P7
    S6 -->|"404 / 409 / druge greske"| P7

    P9 -->|Podaci / status / greska| U

    style CLIENT fill:#eef5ff,stroke:#8eb8ee,color:#24476a
    style SERVER fill:#edf9f1,stroke:#9ed3b0,color:#286b4b

    style D1 fill:#f3e9ff,stroke:#c9a9ed,color:#4c3575
    style D2 fill:#fff3de,stroke:#e4b357,color:#775117

    style AUTH fill:#f3e9ff,stroke:#c9a9ed,color:#4c3575
    style REQUEST fill:#f3e9ff,stroke:#c9a9ed,color:#4c3575
    style CSRF fill:#f3e9ff,stroke:#c9a9ed,color:#4c3575

    style P3 fill:#dcfce7,stroke:#86c99b,color:#166534
    style P4 fill:#dcfce7,stroke:#86c99b,color:#166534

    style ERROR fill:#fff1f2,stroke:#e89aaa,color:#be123c

    style S1 fill:#fff3de,stroke:#e4b357,color:#775117
    style S2 fill:#fff3de,stroke:#e4b357,color:#775117
    style S3 fill:#fff3de,stroke:#e4b357,color:#775117
    style S4 fill:#fff3de,stroke:#e4b357,color:#775117
```

## Opis toka podataka

### 1. Učitavanje kurseva

Nakon provjere sesije frontend šalje autentifikovani
GET zahtjev za učitavanje dostupnih kurseva.

Backend provjerava identitet i dozvole korisnika,
učitava odgovarajuće podatke i vraća rezultat.

Frontend prikazuje samo kurseve koje je server vratio.

### 2. Pregled detalja kursa

Korisnik bira opciju za pregled detalja kursa.

Frontend šalje GET zahtjev sa identifikatorom kursa.

Backend provjerava pravo pristupa konkretnom kursu
i vraća podatke ili odgovarajuću grešku.

### 3. Kreiranje kursa

Korisnik unosi šifru, naziv i opcioni opis kursa.

Frontend normalizuje i validira podatke.

Ako unos nije ispravan, prikazuje se odgovarajuća
poruka greške bez slanja zahtjeva.

Ako je unos ispravan, šalje se POST zahtjev kroz
zajednički autentifikovani HTTP transport sa CSRF zaštitom.

Backend vrši nezavisnu provjeru identiteta, dozvola,
CSRF tokena i validnosti podataka.

Nakon uspješnog kreiranja frontend ponovo učitava
listu dostupnih kurseva.

### 4. Arhiviranje kursa

Korisnik bira opciju za arhiviranje aktivnog kursa.

ArchiveCourseDialog zahtijeva eksplicitnu potvrdu.

Ako korisnik otkaže operaciju, zahtjev se ne šalje.

Nakon potvrde šalje se autentifikovani POST zahtjev
sa identifikatorom kursa i CSRF zaštitom.

Backend provjerava pravo pristupa i izvršava
arhiviranje ukoliko su ispunjeni svi uslovi.

Frontend zatim osvježava listu i prikazuje
trenutno stanje koje je server vratio.

Arhiviranje ne predstavlja fizičko brisanje kursa.

### 5. Obrada rezultata i grešaka

Za obradu očekivanih rezultata koristi se zajednička
Team21Result apstrakcija.

Frontend obrađuje:

- 200 — uspješno učitavanje podataka.
- 201 — uspješno kreiranje kursa.
- 204 — uspješno arhiviranje kursa.
- 400 — neispravan zahtjev.
- 401 — nevažeća ili završena sesija.
- 403 — nedostatak odgovarajućih dozvola.
- 404 — traženi resurs nije dostupan.
- 409 — konflikt ili konkurentna izmjena.
- 5xx — serverska greška.

Nakon odgovora 401 uklanja se stanje prethodne sesije.

Nakon gubitka pristupa uklanjaju se zaštićeni podaci.

Nakon odbijene ili zastarjele operacije, kada je
predviđeno, ponovo se učitava autorizovana lista.

Ako ponovno učitavanje nakon takve operacije ne uspije,
uklanja se prethodna lista kada više nije pouzdana.

Uspješno izvršena operacija se ne ponavlja samo zato
što naknadno osvježavanje liste nije uspjelo.

### 6. Sprečavanje konkurentnih zahtjeva

Zajednički useTeam21Action hook koordinira izvršavanje
asinhronih operacija.

Tokom izvršavanja zahtjeva odgovarajuće kontrole
su onemogućene.

Time se sprečava višestruko pokretanje iste operacije
iz korisničkog interfejsa.

### 7. Granica povjerenja

Browser predstavlja nepouzdanu stranu sistema.

Klijentska validacija, prikaz dugmadi i stanje
korisničkog interfejsa ne predstavljaju bezbjednosne
kontrole na koje se backend može osloniti.

Server je odgovoran za:

- Autentifikaciju.
- Autorizaciju.
- Provjeru CSRF zaštite.
- Validaciju zahtjeva.
- Poslovna pravila.
- Trajno čuvanje podataka.

React state služi isključivo za prikaz serverskih
podataka i upravljanje korisničkim interfejsom.

**Napomena:** Serverski procesi i njihov redoslijed prikazani
su konceptualno, a ne kao precizan redoslijed ASP.NET Core
middleware komponenti. Dijagram opisuje očekivani tok
integrisane aplikacije, dok automatski frontend testovi
koriste simulirane serverske odgovore.
