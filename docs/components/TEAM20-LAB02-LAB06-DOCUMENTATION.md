# TIM 20 – KOMPLETNA DOKUMENTACIJA
## LAB-02 – Metapodaci laboratorija
## LAB-06 – Preduslovi laboratorija i logički put učenja

---

# 1. Osnovne informacije o projektu

| Stavka | Opis |
|---|---|
| Tim | 20 |
| Projektne celine | LAB-02 i LAB-06 |
| GitHub repozitorijum | `owlCoder/security-lab` |
| Glavna grana | `main` |
| Arhitektura | Modularni monolit |
| Backend | C#, .NET, ASP.NET Core |
| Frontend | React, TypeScript |
| Baza podataka | PostgreSQL |
| ORM | Entity Framework Core |
| Testiranje | NUnit, frontend testovi i integracioni testovi |

Cilj Tima 20 je implementacija funkcionalnosti za upravljanje metapodacima laboratorijskih vežbi i upravljanje preduslovima između laboratorija.

LAB-02 omogućava nastavnicima da definišu i menjaju metapodatke laboratorija, dok studentima omogućava pregled tih podataka kroz katalog.

LAB-06 omogućava definisanje odnosa preduslova između laboratorija, proveru ispravnosti tih odnosa i serversku procenu da li student ispunjava uslove za pristup određenoj laboratoriji.

Ovaj dokument objedinjuje:
- opis zahteva;
- implementirane funkcionalnosti;
- arhitekturu sistema;
- dijagrame toka podataka;
- API i međumodulske ugovore;
- bezbednosne mehanizme;
- testiranje i rezultate provera;
- individualne doprinose članova tima;
- GitHub PR evidenciju;
- uputstvo za pokretanje i demonstraciju;
- poznata ograničenja implementacije.

Dokument prvenstveno opisuje stanje integrisane implementacije na glavnoj grani `main`. Zasebni Team 20 demo seed alat koji je dodat u ovom PR-u opisan je posebno kao pomoćni alat; on nije deo produkcionog API-ja niti menja integrisani tok aplikacije. Ostale funkcionalnosti koje se nalaze samo u otvorenim pull request-ovima nisu predstavljene kao deo spojene implementacije.

# 2. Opseg projektnih celina

## 2.1. LAB-02 – Metapodaci laboratorija

LAB-02 obuhvata definisanje, validaciju, čuvanje i prikaz metapodataka laboratorijskih vežbi.

Svaka laboratorija ima osnovne podatke i metapodatke koji omogućavaju studentima i nastavnicima da razumeju njen sadržaj i karakteristike.

Metapodaci obuhvataju:

| Polje | Opis |
|---|---|
| Naziv | Naziv laboratorijske vežbe |
| Cilj | Opis cilja i očekivanog ishoda laboratorije |
| Težina | Nivo težine laboratorije |
| Tip | Kategorija ili tip laboratorijske vežbe |
| Oznake | Skup oznaka koje dodatno opisuju laboratoriju |

Identitet laboratorije i njen naziv pripadaju osnovnom laboratorijskom modulu, dok LAB-02 proširuje laboratoriju dodatnim metapodacima. Metapodaci koriste postojeći `LaboratoryId`.

### Funkcionalnosti implementirane u okviru LAB-02

1. Definisanje modela metapodataka laboratorije.
2. Validacija obaveznih polja i dozvoljenih vrednosti.
3. Provera ograničenja dužine tekstualnih polja.
4. Kreiranje metapodataka.
5. Čitanje metapodataka.
6. Izmena postojećih metapodataka.
7. Povezivanje metapodataka sa postojećom laboratorijom.
8. Čuvanje podataka kroz odgovarajuće repozitorijumske i skladišne ugovore.
9. Nastavnički interfejs za unos i izmenu.
10. Prikaz metapodataka u katalogu laboratorija.
11. Provera vidljivosti laboratorija pre prikazivanja podataka.
12. Vraćanje grešaka validacije koje frontend može da prikaže uz odgovarajuća polja.

### Pravila validacije

Serverska validacija predstavlja konačnu proveru ispravnosti podataka. Klijentska validacija služi kao pomoć korisniku, ali se ne smatra bezbednosnom granicom.

Backend proverava:
- prisustvo obaveznih vrednosti;
- dozvoljene vrednosti za težinu i tip;
- ograničenja dužine tekstualnih polja;
- ispravnost identifikatora laboratorije;
- ispravnost podataka koji se čuvaju.

Neispravni podaci se odbijaju i vraćaju se odgovarajuće greške.

## 2.2. LAB-06 – Preduslovi laboratorija

LAB-06 omogućava definisanje logičkog redosleda rešavanja laboratorijskih vežbi.

Nastavnik može da odredi da određena laboratorija predstavlja preduslov za drugu laboratoriju.

Na primer, student mora prvo da završi laboratoriju A kako bi ispunio uslov za pristup laboratoriji B.

### Funkcionalnosti implementirane u okviru LAB-06

1. Modelovanje odnosa preduslova između laboratorija.
2. Čuvanje odnosa preduslova.
3. Dodavanje preduslova.
4. Uklanjanje preduslova.
5. Čitanje postojećih preduslova.
6. Sprečavanje dodavanja laboratorije kao sopstvenog preduslova.
7. Sprečavanje dupliranih odnosa.
8. Sprečavanje direktnih i indirektnih ciklusa.
9. Provera ciklusa pri konkurentnim upisima u PostgreSQL.
10. Serverska procena dostupnosti laboratorije.
11. Vraćanje liste nedostajućih preduslova.
12. API podrška za upravljanje preduslovima i proveru pristupa.
13. Nastavnički interfejs za upravljanje preduslovima.
14. Studentski prikaz preduslova i statusa dostupnosti laboratorije.

### Pravila za preduslove

Sistem ne dozvoljava:
- da laboratorija bude sama sebi preduslov;
- da se isti preduslov doda više puta;
- da se kreira direktan ciklus;
- da se kreira indirektan ciklus kroz više laboratorija.

Primer nedozvoljenog ciklusa:

```text
Laboratorija A → Laboratorija B
Laboratorija B → Laboratorija C
Laboratorija C → Laboratorija A
```

Ovakav odnos bi onemogućio pravilno određivanje redosleda rešavanja laboratorija i zato se odbacuje.

# 3. Arhitektura sistema

Aplikacija je organizovana kao modularni monolit. To znači da se različite funkcionalnosti nalaze u zasebnim logičkim modulima, ali se izvršavaju u okviru zajedničke aplikacije.

Moduli međusobno komuniciraju preko definisanih interfejsa i ugovora.

Glavne arhitektonske celine su:

1. Frontend – korisnički interfejs.
2. API sloj – prijem i obrada HTTP zahteva.
3. Servisni sloj – poslovna logika.
4. Domen – modeli i pravila.
5. Sloj za pristup podacima – repozitorijumi i skladišni ugovori.
6. PostgreSQL – trajno čuvanje podataka kada je odgovarajuća konfiguracija aktivna.

## 3.1. Arhitektura LAB-02

LAB-02 koristi postojeći laboratorijski identitet i proširuje ga metapodacima.

Frontend omogućava nastavniku unos i izmenu, dok backend obavlja autorizaciju, validaciju i čuvanje podataka.

```mermaid
flowchart TD
    Teacher[Nastavnik] --> Form[Nastavnicka forma]
    Form --> API[Metadata API]

    API --> Auth[Provera identiteta i ovlascenja]
    Auth --> Validator[LaboratoryMetadataValidator]

    Validator -->|Validni podaci| Repository[Metadata Repository]
    Validator -->|Nevalidni podaci| Errors[Greške validacije]

    Repository --> Store[Metadata Store]
    Store --> Database[(PostgreSQL)]

    Student[Student] --> CatalogUI[Katalog laboratorija]
    CatalogUI --> CatalogAPI[Catalog API]

    CatalogAPI --> Visibility[Provera vidljivosti]
    Visibility --> Store
    Store --> CatalogAPI
    CatalogAPI --> CatalogUI
```

### Komponente LAB-02

| Komponenta | Odgovornost |
|---|---|
| `LaboratoryMetadata` | Model metapodataka laboratorije |
| `LaboratoryMetadataValidator` | Serverska validacija metapodataka |
| `ILaboratoryMetadataRepository` | Ugovor za pristup metapodacima |
| `ILaboratoryMetadataStore` | Ugovor za skladištenje metapodataka |
| `PersistentMetadataRepository` | Povezuje API repozitorijum sa perzistentnim skladištem |
| `MetadataCatalogStore` | Omogućava katalogu pristup metapodacima |
| `PostgresLaboratoryStore` | Čitanje i upis podataka u PostgreSQL |
| `TeacherMetadataForm` | Nastavnički interfejs za unos i izmenu |
| `CatalogService` | Priprema podataka za katalog |

Identitet laboratorije i naziv ostaju u nadležnosti osnovnog laboratorijskog modula. LAB-02 koristi postojeći identifikator laboratorije i ne uvodi zaseban identitet laboratorije.

## 3.2. Arhitektura LAB-06

LAB-06 se sastoji od modela preduslova, pravila validacije, repozitorijuma, servisnog sloja i API kontrolera.

```mermaid
flowchart TD
    Teacher[Nastavnik] --> UI[Nastavnicki ekran preduslova]
    UI --> API[PrerequisitesController]

    API --> Authorization[Provera ovlascenja]
    Authorization --> Repository[IPrerequisiteRepository]

    Repository --> Adapter[LabPrerequisiteStoreAdapter]
    Adapter --> Rules[PrerequisiteRules]
    Adapter --> Store[ILabPrerequisiteStore]

    Store --> Database[(PostgreSQL)]

    Student[Student] --> AccessAPI[LabAccessController]
    AccessAPI --> AccessService[PrerequisiteAccessService]

    AccessService --> Repository
    AccessService --> Completion[ICompletedLaboratories]

    Completion --> Provider[NoCompletedLaboratories - privremeni provider]
    AccessService --> Decision[Odluka o pristupu]
    Decision --> Student
```

### Komponente LAB-06

| Komponenta | Odgovornost |
|---|---|
| `PrerequisiteRules` | Pravila ispravnosti odnosa preduslova |
| `IPrerequisiteRepository` | Ugovor za čitanje i upravljanje preduslovima |
| `ILabPrerequisiteStore` | Ugovor za skladištenje preduslova |
| `LabPrerequisiteStoreAdapter` | Povezivanje repozitorijuma sa skladištem |
| `PrerequisiteAccessService` | Procena da li su preduslovi ispunjeni |
| `ICompletedLaboratories` | Ugovor za podatke o završenim laboratorijama |
| `NoCompletedLaboratories` | Privremena implementacija koja ne vraća završene laboratorije |
| `PrerequisitesController` | API za upravljanje preduslovima |
| `LabAccessController` | API za proveru dostupnosti laboratorije |

# 4. Dijagram toka podataka – DFD

## 4.1. LAB-02 – Tok podataka metapodataka

DFD prikazuje tok podataka od nastavnika do baze i od baze do kataloga.

```mermaid
flowchart LR
    subgraph CLIENT["Nepouzdana zona: pregledač (React / TypeScript)"]
        Teacher[Nastavnik]
        Student[Student]
        Form[Forma za metapodatke]
        CatalogUI[Katalog laboratorija]
    end

    subgraph SERVER["Granica poverenja: Platform.Api (serverska zona)"]
        Access[Provera sesije i prava<br/>RequireAccess]
        API[Metadata API<br/>POST / GET / PATCH]
        Validation[LaboratoryMetadataValidator<br/>obavezna polja, dozvoljene vrednosti, dužine]
        Catalog[Catalog API<br/>CatalogVisibilityPolicy]
        Repository[ILaboratoryMetadataRepository]
    end

    subgraph STORAGE["Granica skladišta"]
        DB[(PostgreSQL<br/>authoring.laboratories)]
    end

    Teacher -->|Unos metapodataka| Form
    Form -->|HTTP zahtev + sesija| Access
    Access -->|401 / 403| Form
    Access -->|Dozvoljeno| API
    API --> Validation
    Validation -->|400: greške po poljima| Form
    Validation -->|Ispravni podaci| Repository
    Repository -->|Upis i čitanje| DB
    API -->|201 / 200 / 409 / 503| Form

    Student -->|Pregled kataloga| CatalogUI
    CatalogUI -->|HTTP zahtev + sesija| Access
    Access -->|Dozvoljeno| Catalog
    Catalog -->|Čitanje metapodataka| Repository
    Catalog -->|200: samo vidljive laboratorije| CatalogUI
```

Okviri (`subgraph`) označavaju zone poverenja: sve što dolazi iz pregledača je nepouzdano, pa server ponovo proverava sesiju, prava i ulaz pre nego što podatak stigne do skladišta.

### Opis toka

1. Nastavnik unosi podatke u formu.
2. Forma šalje zahtev backend API-ju.
3. Backend proverava identitet i ovlašćenja korisnika.
4. Metapodaci se validiraju.
5. Ako podaci nisu validni, vraćaju se greške.
6. Ako su validni, podaci se prosleđuju repozitorijumu.
7. Repozitorijum čuva podatke u odgovarajućem skladištu.
8. Katalog čita podatke i vraća samo dozvoljene informacije.
9. Student vidi metapodatke laboratorije u katalogu.

## 4.2. LAB-06 – Tok podataka preduslova

```mermaid
flowchart LR
    subgraph CLIENT["Nepouzdana zona: pregledač (React / TypeScript)"]
        Teacher[Nastavnik]
        Student[Student]
        UI[Nastavnički ekran za preduslove]
        StudentUI[Studentski prikaz preduslova]
    end

    subgraph SERVER["Granica poverenja: Platform.Api (serverska zona)"]
        Access[Provera sesije i prava<br/>prerequisites.author-only]
        API[PrerequisitesController<br/>GET / POST / DELETE]
        Model[LabPrerequisite.Create<br/>prazan ID, samoreferenca]
        Adapter[LabPrerequisiteStoreAdapter<br/>provera duplikata, učitavanje lanca, upis]
        Rules[PrerequisiteRules.WouldCreateCycle<br/>provera ciklusa]
        AccessAPI[LabAccessController<br/>aktivan nalog, članstvo, vidljivost]
        AccessService[PrerequisiteAccessService]
        Completion[ICompletedLaboratories<br/>trenutno NoCompletedLaboratories]
    end

    subgraph STORAGE["Granica skladišta"]
        Lock[Transakcija + pg_advisory_xact_lock]
        DB[(PostgreSQL<br/>authoring.lab_prerequisites)]
    end

    Teacher -->|Dodavanje / uklanjanje| UI
    UI -->|HTTP zahtev + sesija| Access
    Access -->|403| UI
    Access -->|Dozvoljeno| API
    API --> Model
    Model -->|400: neispravan preduslov| UI
    API --> Adapter
    Adapter --> Rules
    Adapter -->|Duplikat, lanac i upis u istoj transakciji pod ključem| Lock
    Lock --> DB
    API -->|409: duplikat / ciklus| UI
    API -->|200 / 201 / 204 / 404 / 503| UI

    Student -->|Otvaranje laboratorije| StudentUI
    StudentUI -->|HTTP zahtev + sesija| AccessAPI
    AccessAPI -->|401 / 404| StudentUI
    AccessAPI --> AccessService
    AccessService -->|Čitanje preduslova| DB
    AccessService --> Completion
    AccessService -->|IsUnlocked + nedostajući preduslovi| AccessAPI
    AccessAPI -->|200 / 503| StudentUI
```

Granice poverenja su iste kao u LAB-02 toku: zahtev iz pregledača se ne smatra pouzdanim, a odluke o pravu, ispravnosti preduslova i dostupnosti laboratorije donosi server. Odgovornosti su razdvojene: `LabPrerequisite.Create` odbija prazan ID i samoreferencu, `LabPrerequisiteStoreAdapter` proverava duplikat, učitava lanac preduslova i upisuje vezu, a `PrerequisiteRules.WouldCreateCycle` odlučuje da li bi nova veza napravila ciklus. Provera duplikata, provera ciklusa i upis izvršavaju se u istoj transakciji pod `pg_advisory_xact_lock`. `GET` vraća 200 sa listom preduslova, `POST` 201, `DELETE` 204, a nepostojeća tražena laboratorija 404.

### Opis toka

1. Nastavnik bira laboratoriju kojoj želi da doda preduslov.
2. Backend proverava identitet i ovlašćenja nastavnika.
3. Proveravaju se identifikatori i pravila odnosa.
4. Proverava se da li bi novi odnos izazvao ciklus.
5. Ispravan odnos se čuva u bazi.
6. Student zahteva proveru dostupnosti laboratorije.
7. Backend učitava preduslove.
8. Servis proverava podatke o završenim laboratorijama preko odgovarajućeg ugovora.
9. Servis formira odluku o dostupnosti.
10. API vraća informaciju da li je laboratorija otključana i koji preduslovi nedostaju.

**Važno:** U trenutnoj implementaciji izvor stvarnih podataka o završenim laboratorijama nije povezan. Zbog toga se u aplikaciji koristi privremeni `NoCompletedLaboratories` provider.

# 5. API i međumodulski ugovori

## 5.1. LAB-02 API

Nastavnički frontend koristi sledeće API operacije:

| HTTP metoda | Endpoint | Namena |
|---|---|---|
| `GET` | `/api/courses` | Učitavanje kurseva za izbor |
| `POST` | `/api/laboratories/` | Kreiranje laboratorije sa nazivom i kursom |
| `POST` | `/api/laboratories/{id}/metadata` | Kreiranje metapodataka |
| `GET` | `/api/laboratories/{id}/metadata` | Učitavanje metapodataka |
| `PATCH` | `/api/laboratories/{id}/metadata` | Izmena metapodataka |
| `PATCH` | `/api/laboratories/{id}/title` | Izmena naziva laboratorije |
| `GET` | `/api/catalog/` | Pregled kataloga |
| `GET` | `/api/catalog/{id}` | Pregled detalja laboratorije |

Nastavnički ekran koristi rute:

- `teacher/labs/new` – unos nove laboratorije;
- `teacher/labs/:labId/edit` – izmena postojeće laboratorije.

## 5.2. LAB-06 API

U okviru LAB-06 implementirane su sledeće rute:

| HTTP metoda | Endpoint | Namena |
|---|---|---|
| `GET` | `/api/laboratories/{laboratoryId}/access` | Provera dostupnosti laboratorije |
| `GET` | `/api/laboratories/{id}/prerequisites` | Pregled preduslova |
| `POST` | `/api/laboratories/{id}/prerequisites` | Dodavanje preduslova |
| `DELETE` | `/api/laboratories/{id}/prerequisites/{requiredLaboratoryId}` | Uklanjanje preduslova |

## 5.3. Međumodulski ugovori

| Ugovor | Namena |
|---|---|
| `ILaboratoryMetadataRepository` | Pristup metapodacima laboratorija |
| `ILaboratoryMetadataStore` | Skladištenje metapodataka |
| `ILaboratoryStore` | Skladištenje osnovnih podataka laboratorije |
| `IPrerequisiteRepository` | Čitanje i upravljanje preduslovima |
| `ILabPrerequisiteStore` | Skladištenje odnosa preduslova |
| `ICompletedLaboratories` | Ugovor za podatke o završenim laboratorijama |
| `IPrerequisiteAccessService` | Servis za procenu ispunjenosti preduslova |

Ugovori omogućavaju da moduli koriste jasno definisane interfejse bez direktnog oslanjanja na internu implementaciju drugih modula.

# 6. Bezbednosni mehanizmi

Bezbednost je primenjena kroz serversku proveru identiteta, autorizaciju, validaciju ulaza, kontrolu pristupa resursima i zaštitu integriteta podataka.

## 6.1. Autentikacija i autorizacija

- Zahtevi se obrađuju u kontekstu autentifikovane sesije.
- Proverava se identitet korisnika.
- Proverava se status naloga.
- Proverava se članstvo u kursu.
- Proveravaju se ovlašćenja nastavnika za upravljanje laboratorijama i preduslovima.
- Student ne može da menja odnose preduslova.
- Serverska provera predstavlja konačnu odluku o pristupu.

## 6.2. Bezbednost metapodataka

- Backend ponavlja validaciju svih relevantnih podataka.
- Neispravne vrednosti se odbacuju.
- Pristup nacrtima laboratorija je zaštićen.
- Katalog proverava vidljivost laboratorije.
- Podaci nedostupnih laboratorija ne treba da budu izloženi neovlašćenim korisnicima.

## 6.3. Bezbednost preduslova

- Zabranjeno je samoreferenciranje.
- Zabranjeno je dupliranje odnosa.
- Sprečavaju se direktni i indirektni ciklusi.
- Provera ciklusa i upis odnosa izvršavaju se u istoj PostgreSQL transakciji.
- Koristi se transakcijski advisory lock radi zaštite od konkurentnih upisa koji bi mogli da naprave ciklus.
- Nedostupnost podataka o završenim laboratorijama ne sme da dovede do neosnovanog odobravanja pristupa.


### 6.3.1. LAB-06 tabela pretnji, kontrola, testova i dokaza

| Pretnja | Kontrola | Test | Dokaz |
|---|---|---|---|
| Ciklični lanac blokira laboratorije | Obilazak lanca i `WouldCreateCycle` | `AddAsync_TwoLaboratoryCycle_IsRejected`, `AddAsync_ThreeLaboratoryCycle_IsRejected` | Rezultat je `WouldCreateCycle`; veza se ne upisuje |
| Dva nastavnika istovremeno dodaju suprotne preduslove | Provera ciklusa i upis u jednoj PostgreSQL transakciji pod `pg_advisory_xact_lock` | `AddAsync_TwoTeachersAtSameTime_OnlyOneDirectionIsSaved`, `AddAsync_CycleInDatabase_IsRejected` | Jedan zahtev dobija `Added`, drugi `WouldCreateCycle`; čuva se tačno jedan red |
| Student nije završio obaveznu laboratoriju | `PrerequisiteAccessService` proverava završene laboratorije | `CheckAccessAsync_PrerequisiteNotCompleted_ReturnsLocked` | `IsUnlocked` je false i vraća se nedostajući preduslov |
| Prosleđen je neispravan identifikator | Validacija ID-ja u domenu i servisu | `CheckAccessAsync_EmptyStudentId_ReturnsFailure`, `CheckAccessAsync_EmptyLaboratoryId_ReturnsFailure` | Vraća se neuspešan rezultat; pristup ostaje zaključan |
| Klijent pokušava da zaobiđe proveru preduslova | Odluka se donosi na serveru; enforcement u toku pokretanja pokušaja čeka ASN-04 integraciju | Testovi API-ja i servisa preduslova | API ne veruje klijentskim tvrdnjama o završetku; puna kontrola pri startu pokušaja ostaje na integraciji sa Timom 15 |

## 6.4. Granice poverenja

Pregledač i frontend predstavljaju nepouzdanu zonu.

Backend je odgovoran za:
- proveru identiteta;
- proveru prava;
- validaciju ulaza;
- odluke o dostupnosti;
- zaštitu podataka;
- komunikaciju sa bazom.

Frontend prikazuje rezultate serverske obrade i ne predstavlja bezbednosnu granicu.

Granice poverenja prikazane su i na DFD dijagramima u odeljku 4: nepouzdana zona (pregledač), granica poverenja `Platform.Api` i granica skladišta (PostgreSQL).

# 7. Korisnički interfejs

## 7.1. Nastavnički ekran za metapodatke

Nastavnik može da:
- otvori formu za kreiranje laboratorije;
- izabere kurs;
- unese naziv;
- unese cilj;
- izabere težinu;
- izabere tip;
- unese oznake;
- sačuva metapodatke;
- otvori postojeću laboratoriju;
- izmeni naziv i metapodatke;
- vidi greške koje backend vrati.

Forma koristi API klijente `api/labs.ts` i `api/labMetadata.ts`.

Klijentska validacija pomaže pri unosu, ali backend sprovodi konačnu validaciju i autorizaciju.

## 7.2. Katalog laboratorija

Studenti kroz katalog vide:
- naziv laboratorije;
- cilj;
- tip;
- težinu;
- oznake;
- status dostupnosti;
- nedostajuće preduslove kada je laboratorija zaključana.

Katalog koristi:
- `GET /api/catalog/`;
- `GET /api/catalog/{id}`;
- `GET /api/laboratories/{id}/access`.

Ako server ne vrati ispravnu odluku o pristupu, frontend prikazuje nepoznato stanje. Ne sme samostalno da označi laboratoriju kao otključanu.

Ako laboratorija nije dostupna studentu, korisnički interfejs ne treba da otkriva njen identifikator ili nedozvoljene detalje.

## 7.3. Studentski prikaz preduslova

Na studentskom prikazu laboratorije prikazuje se informacija o tome da li je laboratorija dostupna i koji uslovi nedostaju.

Prikaz koristi serverski odgovor i ne izračunava samostalno da li su preduslovi ispunjeni.

## 7.4. Nastavnički ekran za upravljanje preduslovima

Implementiran je interfejs za:
- pregled preduslova;
- dodavanje preduslova;
- uklanjanje preduslova;
- prikaz grešaka koje vraća backend.

U integrisanoj implementaciji na `main` nastavnički ekran koristi ručni unos ID-ja laboratorije i prikazuje ID-jeve umesto naziva. Izbor po nazivu iz autorizovanog kataloga nalazi se u otvorenom PR-u #545 i nije deo integrisane implementacije.

# 8. Testiranje i verifikacija

Testiranje obuhvata domenske testove, testove validacije, API testove, integracione testove, frontend testove i provere rada sa PostgreSQL bazom.

## 8.1. LAB-02 test scenariji

Pozitivni scenariji:
- kreiranje validnih metapodataka;
- čitanje metapodataka;
- izmena postojećih metapodataka;
- povezivanje metapodataka sa laboratorijom;
- prikaz metapodataka u katalogu;
- učitavanje nacrta kroz zaštićeni API.

Negativni scenariji:
- nedostajuća obavezna polja;
- neispravne vrednosti;
- prekoračenje dozvoljene dužine;
- neovlašćen pristup;
- pokušaj čitanja nedostupnog nacrta;
- neispravni zahtevi prema API-ju.

## 8.2. LAB-06 test scenariji

Pozitivni scenariji:
- dodavanje validnog preduslova;
- čitanje preduslova;
- uklanjanje preduslova;
- provera dostupnosti laboratorije;
- vraćanje nedostajućih preduslova.

Negativni scenariji:
- laboratorija kao sopstveni preduslov;
- prazan identifikator;
- duplirani preduslov;
- ciklus od dve laboratorije;
- ciklus od tri laboratorije;
- istovremeni pokušaji dodavanja suprotnih odnosa;
- nedostupnost podataka za proveru završetka laboratorija;
- neautorizovan pristup.


### 8.2.1. LAB-06: zahtev → kod → test

| Zahtev | Kod | Testovi |
|---|---|---|
| Laboratorija ne može biti sama sebi preduslov | `LabPrerequisite` | `Create_SameLaboratory_IsRejected` |
| Nema dupliranih preduslova | `PrerequisiteRules.IsDuplicate`, `InMemoryPrerequisiteRepository.AddAsync` | `PrerequisiteRulesTests.IsDuplicate_SamePairExists_ReturnsTrue`, `InMemoryPrerequisiteRepositoryTests.AddAsync_Duplicate_IsRejected` |
| Nema direktnih ni indirektnih ciklusa | `PrerequisiteRules.WouldCreateCycle`, `LabPrerequisiteStoreAdapter` | `AddAsync_TwoLaboratoryCycle_IsRejected`, `AddAsync_ThreeLaboratoryCycle_IsRejected`, `AddAsync_CycleInDatabase_IsRejected` |
| Konkurentni upisi ne mogu napraviti ciklus | `PostgresLaboratoryStore.RunInPrerequisiteLockAsync` | `AddAsync_TwoTeachersAtSameTime_OnlyOneDirectionIsSaved` |
| Uklanjanje briše postojeću vezu | `PostgresLaboratoryStore.RemoveAsync` | `RemoveAsync_ExistingPrerequisite_IsDeletedFromDatabase` |
| Zaključana laboratorija prikazuje nedostajuće preduslove | `PrerequisiteAccessService` | `CheckAccessAsync_PrerequisiteNotCompleted_ReturnsLocked` |
| API izlaže upravljanje preduslovima | `PrerequisitesController` | Testovi kontrolera/API-ja, gde su konfigurisani |
| API izlaže procenu dostupnosti laboratorije | `LabAccessController` | Testovi kontrolera/API-ja, gde su konfigurisani |

### 8.2.2. Izolovani PostgreSQL testovi

Pokrenuti iz korena repozitorijuma, uz aktivan Docker Desktop:

```powershell
./scripts/test-prerequisites-postgres.ps1
```

Skripta kreira i uklanja sopstveni privremeni PostgreSQL kontejner vezan samo za loopback interfejs. Testna konekcija se prosleđuje kroz `LAB06_TEST_POSTGRES`; samo podešavanje `ConnectionStrings__Authoring` ne uključuje ove DB testove. Skripta proverava da su svi testovi izvršeni bez preskakanja i da je najmanje pet `PrerequisiteDatabaseTests` uspešno prošlo. Ne koristi razvojnu ili zajedničku bazu. Nikada ne prosleđivati kredencijale zajedničke baze.

## 8.3. Evidentirani rezultati lokalnih provera i CI provera

U prethodno dokumentovanim lokalnim proverama zabeleženi su sledeći rezultati:

| Provera | Rezultat |
|---|---|
| Odabrani frontend testovi | 74 uspešna testa |
| Frontend produkcioni build | Uspešan |
| Backend solution build | Uspešan, uz upozorenja |
| `Platform.Prerequisites.Tests` – lokalni run bez `LAB06_TEST_POSTGRES` | 92 uspešna, 0 neuspešnih, 5 preskočenih |
| `Platform.LabMetadata.Tests` | 27 uspešnih, 0 neuspešnih |
| Team 20 demo seed | Prethodno lokalno provereni izolovani seed alat (iz PR-a #545); skripta i .NET alat su sada uključeni i u ovaj PR #573, ali još nisu deo `main` |
| Ponovljena provera demo seed-a | Uspešna u prethodnoj lokalnoj proveri seed alata iz PR-a #545 |

Pet testova je bilo preskočeno u navedenom lokalnom pokretanju zato što `LAB06_TEST_POSTGRES` nije bio podešen. To nije rezultat kompletnog PostgreSQL testa.

**GitHub Actions rezultat za LAB-06 na commit-u PR-a #545:** [`Starter checks` run #1580](https://github.com/owlCoder/security-lab/actions/runs/47534485875) pokrenuo je `scripts/test-prerequisites-postgres.ps1` uz izolovanu PostgreSQL bazu: 97/97 uspešnih, 0 neuspešnih, 0 preskočenih, uključujući 5 PostgreSQL DB testova. U logu je zabeleženo `LAB-06 PostgreSQL PASS: 97/97, database tests: 5`. Ovo je rezultat CI izvršavanja na commit-u PR-a #545, a ne novo pokretanje u okviru PR-a #573. CI skripta pada ako bilo koji test bude preskočen.

Backend build je završen uspešno, ali je prijavio upozorenja. Ovi rezultati predstavljaju evidentirane lokalne i prijavljene CI provere, a ne potvrdu da je kompletna testna kolekcija celog projekta prošla.

# 9. Baza podataka i perzistencija

LAB-02 i LAB-06 koriste definisane skladišne ugovore i odgovarajuće adaptere.

Za LAB-02:
- osnovni podaci laboratorije i metapodaci povezani su preko identifikatora laboratorije;
- `PostgresLaboratoryStore` omogućava čitanje i upis metapodataka;
- `PersistentMetadataRepository` povezuje API repozitorijum sa skladišnim ugovorom;
- `MetadataCatalogStore` omogućava katalogu pristup metapodacima.

Za LAB-06:
- odnosi preduslova čuvaju se preko `ILabPrerequisiteStore`;
- `LabPrerequisiteStoreAdapter` povezuje skladište sa repozitorijumom;
- ciklus se proverava pre upisa;
- upis se izvršava u transakciji uz advisory lock.

### Razvojno i produkciono skladištenje

U razvojnom režimu mogu se koristiti memorijske implementacije.

PostgreSQL putanja zavisi od odgovarajuće konfiguracije konekcije. Bez podešene konekcije podaci koji se čuvaju u memorijskom skladištu nisu trajni nakon restarta aplikacije.

# 10. Individualni doprinosi članova tima

Sledeća tabela objedinjuje doprinose sa KT1 i KT2. U tabeli su navedeni članovi tima, njihova zaduženja i PR-ovi koji predstavljaju dokaz rada u repozitorijumu.

| Br. | Član tima | GitHub nalog | Individualni doprinos | GitHub PR |
|---:|---|---|---|---|
| 1 | Dragana Nikić | `dragananikic` | Definisanje modela metapodataka laboratorije, uključujući cilj, težinu, tip i oznake. Rad na API-ju za dodavanje, uklanjanje i pregled preduslova. Doprinos autentikaciji sesije, Result obrascu, autorizaciji i integracionim testovima za upravljanje preduslovima. | [#43](https://github.com/owlCoder/security-lab/pull/43), [#97](https://github.com/owlCoder/security-lab/pull/97), [#362](https://github.com/owlCoder/security-lab/pull/362), [#373](https://github.com/owlCoder/security-lab/pull/373), [#469](https://github.com/owlCoder/security-lab/pull/469) |
| 2 | Dušan Bračika | `dbracika29` | Implementacija trajnog čuvanja podataka za LAB-02 i LAB-06, PostgreSQL integracija, `AuthoringDbContext`, migracije i repozitorijumi. Doprinos testiranju DI opsega, izolaciji integracionih testova i obradi konkurentnih izmena revizija laboratorija. | [#56](https://github.com/owlCoder/security-lab/pull/56), [#360](https://github.com/owlCoder/security-lab/pull/360), [#459](https://github.com/owlCoder/security-lab/pull/459) |
| 3 | Danijela Savić | `danijelasavic1802` | Serverska validacija metapodataka laboratorije, validacija obaveznih polja, ograničenja dužine i vraćanje grešaka po poljima. Proširenje testova za granične vrednosti i neispravne ulaze. | [#77](https://github.com/owlCoder/security-lab/pull/77), [#389](https://github.com/owlCoder/security-lab/pull/389) |
| 4 | Anastasija Andrić | `andricanastasija` | Implementacija nastavničkog API-ja za kreiranje, čitanje i izmenu metapodataka. Provere prava pristupa, GET testovi, API dokumentacija i zabrana izmene metapodataka arhiviranih laboratorija. | [#130](https://github.com/owlCoder/security-lab/pull/130), [#392](https://github.com/owlCoder/security-lab/pull/392), [#393](https://github.com/owlCoder/security-lab/pull/393), [#416](https://github.com/owlCoder/security-lab/pull/416) |
| 5 | Sara Radojičić | `radojicicsara` | Implementacija kataloga laboratorija i API-ja za pregled liste i detalja. Filtriranje, pravila vidljivosti, testovi metapodataka i PostgreSQL integracija. Doprinos obradi grešaka i regresionim testovima. PR #545 sadrži dodatak za izbor preduslova po nazivu; zasebni demo seed fajlovi iz tog PR-a preneti su u ovaj PR #573. Nijedna od tih izmena još nije integrisana u `main`. | [#139](https://github.com/owlCoder/security-lab/pull/139), [#385](https://github.com/owlCoder/security-lab/pull/385), [#519](https://github.com/owlCoder/security-lab/pull/519), [#536](https://github.com/owlCoder/security-lab/pull/536), [#545 – otvoren](https://github.com/owlCoder/security-lab/pull/545) |
| 6 | Teodora Vasiljević | `teodorav79` | Implementacija nastavničke forme za unos i izmenu metapodataka laboratorije. Povezivanje forme sa API-jem, izbor kursa, prikaz serverskih grešaka, učitavanje nacrta i izmena podataka. Doprinos povezivanju laboratorijskih resursa sa centralnom proverom pristupa. | [#145](https://github.com/owlCoder/security-lab/pull/145), [#356](https://github.com/owlCoder/security-lab/pull/356) |
| 7 | Sara Marković | `msara24` | Implementacija studentskog kataloga laboratorija, kartica sa metapodacima, pretrage i filtera. Prikaz zaključanih laboratorija i uslova otključavanja. Testovi prikaza otključanih i zaključanih laboratorija i dokumentovanje ograničenja. | [#159](https://github.com/owlCoder/security-lab/pull/159), [#388](https://github.com/owlCoder/security-lab/pull/388) |
| 8 | Danijela Lučić | `danijela76` | Implementacija modela preduslova i pravila protiv samoreferenciranja, dupliranja i ciklusa. Bezbedan konkurentni upis u PostgreSQL: uzimanje advisory lock-a u postojećoj transakciji, uz izolovanu test bazu i CI skriptu `scripts/test-prerequisites-postgres.ps1` koja prosleđuje `LAB06_TEST_POSTGRES`. | [#41](https://github.com/owlCoder/security-lab/pull/41) (zatvoren bez spajanja; commitovi uključeni kroz [#79](https://github.com/owlCoder/security-lab/pull/79)), [#79](https://github.com/owlCoder/security-lab/pull/79) (koautor), [#213](https://github.com/owlCoder/security-lab/pull/213) |
| 9 | Anđela Nosović | `nosa-18` | Implementacija serverske provere preduslova i dostupnosti laboratorije, servisa za procenu pristupa, API integracije i provere autentifikovane sesije. Testiranje odluka o pristupu. Integracija sa stvarnim podacima o završenim laboratorijama i tokom pokretanja pokušaja nije deo završene implementacije. | [#79](https://github.com/owlCoder/security-lab/pull/79), [#152](https://github.com/owlCoder/security-lab/pull/152), [#273](https://github.com/owlCoder/security-lab/pull/273), [#295](https://github.com/owlCoder/security-lab/pull/295) |
| 10 | Emilija Rikić | `emilijarikic10` | Implementacija nastavničkog interfejsa za pregled, dodavanje i uklanjanje preduslova. API klijent i mapiranje grešaka. Studentski prikaz preduslova na stranici detalja laboratorije, validacija odgovora i frontend testovi. | [#155](https://github.com/owlCoder/security-lab/pull/155), [#381](https://github.com/owlCoder/security-lab/pull/381) |

Pull request #545 je izvorni PR za izbor preduslova po nazivu i demo seed pripremu. U ovaj PR #573 preneti su samo seed skripta i samostalni .NET seed alat; UI izbor preduslova po nazivu nije prenet i nije deo `main`.

Individualni doprinosi vrednuju se na osnovu koda, istorije Git izmena, testova, dokumentacije i sposobnosti člana tima da objasni svoj deo sistema.

# 11. Evidencija zadataka – Tapiz Boards

Za organizaciju rada i praćenje individualnih obaveza korišćena je platforma Tapiz Boards.

**Tapiz – projekat Tima 20:**

https://tapiz-boards-oss-ten.vercel.app/projects/e7b3307b-cd88-450b-aad8-b7cb6d27ad7f/sprints

Na platformi su evidentirana zaduženja članova tima, uključujući:
- definisanje metapodataka laboratorije;
- trajno čuvanje podataka;
- validaciju metapodataka;
- kontrolu pristupa upravljanju laboratorijama;
- pretragu i pregled laboratorija;
- nastavničku formu;
- prikaz kataloga i statusa laboratorija;
- definisanje preduslova;
- serversku proveru dostupnosti;
- upravljanje preduslovima.

Tapiz služi za evidenciju zadataka i organizaciju rada, dok GitHub pull request-ovi i commit istorija predstavljaju dokaz konkretnih izmena u kodu.

# 12. Pokretanje aplikacije

Aplikacija se pokreće prema uputstvu iz glavnog `README.md` fajla repozitorijuma.

## 12.1. Preuzimanje projekta

```bash
git clone https://github.com/owlCoder/security-lab.git
cd security-lab
```

## 12.2. Pokretanje backend-a

U prvom terminalu:

```bash
cd backend/Platform.Api
dotnet run --urls http://localhost:5080
```

Provera rada API-ja:

```text
http://localhost:5080/api/health
```

Očekuje se JSON odgovor sa statusom `ok`.

## 12.3. Pokretanje frontend-a

U drugom terminalu:

```bash
cd frontend
npm ci
npm run dev
```

Frontend se otvara na:

```text
http://localhost:5173
```

Frontend prosleđuje API zahteve na backend koji radi na portu 5080.

## 12.4. PostgreSQL konfiguracija

Za funkcionalnosti koje zahtevaju PostgreSQL potrebno je:
1. Kopirati `.env.example` u `.env`.
2. Podesiti lokalne vrednosti za bazu i razvojne naloge.
3. Pokrenuti PostgreSQL:

```bash
docker compose up -d db
```

Provera statusa:

```bash
docker compose ps
```

Konekcioni stringovi moraju biti podešeni u skladu sa konfiguracijom aplikacije.

Ne treba komitovati `.env` fajl niti lozinke i tajne u repozitorijum.

### LAB-06 – izolovani PostgreSQL testovi

Za pokretanje svih LAB-06 testova, uključujući testove konkurentnog upisa u PostgreSQL, pokrenuti iz korena repozitorijuma:

```powershell
./scripts/test-prerequisites-postgres.ps1
```

Skripta sama kreira i uklanja privremeni PostgreSQL kontejner, ograničen na loopback interfejs. Ne koristi razvojnu bazu. Interno postavlja `LAB06_TEST_POSTGRES`, proverava da nema preskočenih testova i zahteva najmanje pet uspešnih DB testova. Za ručnu konfiguraciju testova koristi se `LAB06_TEST_POSTGRES`; `ConnectionStrings__Authoring` sama po sebi ne uključuje testove nad PostgreSQL-om.


# 13. Demonstracija funkcionalnosti

Demonstracija treba da pokaže stvarne funkcionalnosti koje su dostupne u integrisanoj aplikaciji.

## 13.1. LAB-02 – Predlog demonstracije

1. Pokrenuti backend i frontend.
2. Prijaviti se kao nastavnik.
3. Otvoriti nastavničku stranicu za kreiranje laboratorije.
4. Izabrati kurs.
5. Uneti naziv laboratorije.
6. Uneti cilj, težinu, tip i oznake.
7. Sačuvati laboratoriju.
8. Otvoriti stranicu za izmenu laboratorije.
9. Učitati postojeće metapodatke.
10. Izmeniti jednu ili više vrednosti.
11. Sačuvati izmene.
12. Prikazati katalog i proveriti da se metapodaci prikazuju.

## 13.2. LAB-06 – Predlog demonstracije

1. Prijaviti se kao nastavnik.
2. Otvoriti ekran za upravljanje preduslovima.
3. Pregledati postojeće preduslove.
4. Dodati validan preduslov.
5. Pokušati dodavanje neispravnog odnosa.
6. Prikazati da sistem odbacuje neispravan odnos.
7. Prijaviti se kao student.
8. Otvoriti katalog laboratorija.
9. Prikazati status dostupnosti i nedostajuće preduslove.
10. Prikazati da frontend ne označava laboratoriju kao otključanu kada server ne vrati validnu odluku.

Pri demonstraciji treba jasno navesti da stvarni podaci o završenim laboratorijama nisu povezani i da je za njih registrovan privremeni provider.

## 13.3. Team 20 demo seed – izolovana PostgreSQL baza

Uz ovaj PR uključeni su `scripts/seed-team20-demo.ps1` i samostalni .NET alat `tools/Team20.DemoSeed`. Skripta pokreće novu, nasumično imenovanu PostgreSQL 17 bazu u Docker kontejneru, vezanu samo za loopback interfejs, i prosleđuje konekciju alatu kroz privremenu promenljivu `TEAM20_DEMO_POSTGRES`.

Pokretanje iz korena repozitorijuma:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/seed-team20-demo.ps1 -VerifyRepeat -CleanUp
```

Seed priprema tri sintetičke laboratorije i jednu vezu preduslova. `-VerifyRepeat` proverava da ponovljeno izvršavanje ne pravi duplikate, a `-CleanUp` uklanja namenski kontejner po uspešnom završetku. Bez `-CleanUp`, kontejner ostaje pokrenut radi pregleda i može se ukloniti komandom koju skripta ispiše. Manifest ne sadrži konekcioni string, lozinke, sesije ili stvarne studentske podatke.

Seed alat odbija nenamensku bazu i ne prepisuje izmenjene ili strane zapise. Ne popunjava Identity naloge, članstva na kursu, objave LAB-04/REV, završene laboratorije niti pokušaje. Zbog toga uspešan seed nije sam po sebi kompletna browser demonstracija. Ovo je pomoćni demo alat, a ne migracija ili deo produkcionog API-ja.

# 14. Poznata ograničenja trenutne implementacije

Ovaj odeljak je važan jer dokumentacija treba da odgovara stvarnom stanju sistema.

## 14.1. LAB-06 – Podaci o završenim laboratorijama

Ugovor `ICompletedLaboratories` postoji i koristi se u `PrerequisiteAccessService`.

Međutim, stvarni izvor podataka o završenim laboratorijama nije povezan.

U `Platform.Api` registrovan je `NoCompletedLaboratories`, koji vraća prazan skup završenih laboratorija.

Zbog toga sistem u trenutnom stanju ne može da potvrdi da je student zaista završio neki preduslov.

Ovo je privremena fail-closed implementacija: ne daje neosnovano odobrenje pristupa.

## 14.2. Integracija sa pokretanjem pokušaja

LAB-06 obezbeđuje servis za proveru preduslova i API za proveru dostupnosti.

Međutim, provera preduslova nije integrisana u kompletan tok pokretanja pokušaja laboratorije.

Pokretanje pokušaja pripada odgovornosti drugog modula i tima 15. U postojećoj dokumentaciji LAB-06 navodi se da je potrebna integracija sa tim timom.

Zbog toga se ne tvrdi da je LAB-06 već nametnuo proveru preduslova u svakom pokušaju pokretanja laboratorije.

## 14.3. Perzistencija

Trajno čuvanje podataka zavisi od konfiguracije PostgreSQL konekcije i odgovarajuće implementacije skladišta.

U razvojnom režimu mogu se koristiti memorijske implementacije, čiji se podaci gube nakon restarta aplikacije.

## 14.4. Katalog i broj zahteva

Studentski katalog za proveru statusa pristupa poziva endpoint za svaku laboratoriju posebno.

Ovakav pristup je funkcionalan za manji broj laboratorija, ali bi za veći broj laboratorija mogao da se optimizuje objedinjavanjem informacija o dostupnosti.

## 14.5. Nastavnički ekran za preduslove

Trenutna implementacija koristi ručni unos ID-ja laboratorije i prikazuje identifikatore umesto naziva.

Izbor preduslova po nazivu iz kataloga bio je predložen u PR-u #545, ali nije prenet u ovaj PR #573 i nije deo spojene implementacije `main`.

# 15. Korišćenje alata veštačke inteligencije

Tokom izrade projekta korišćeni su alati veštačke inteligencije, uključujući ChatGPT i Claude, kao pomoćna sredstva u razvoju.

Alati su korišćeni za:
- razumevanje projektne specifikacije;
- analizu postojeće arhitekture;
- razmatranje mogućih implementacionih rešenja;
- pomoć pri pisanju i refaktorisanja koda;
- pripremu i proširenje testova;
- otklanjanje grešaka;
- analizu rezultata testiranja;
- pripremu i unapređenje tehničke dokumentacije.

Predlozi generisani uz pomoć AI alata proveravani su i prilagođavani postojećoj strukturi projekta.

Članovi tima ostaju odgovorni za ispravnost, bezbednost i kvalitet implementacije. Svaki član treba da bude sposoban da objasni svoj kod, testove i tehničke odluke.

# 16. Rad u zajedničkom Git repozitorijumu

Rad na projektu organizovan je kroz zasebne radne grane i GitHub pull request-ove.

Po pravilima predmeta:
- direktno slanje izmena na `main` nije dozvoljeno;
- funkcionalnosti se razvijaju na zasebnim granama;
- pull request treba povezati sa odgovarajućim Tapiz zadatkom;
- pre spajanja je potrebno odobrenje člana drugog tima;
- automatizovane CI provere moraju biti uspešne;
- autor ne može sam sebi odobriti pull request;
- međutimnički pregled obuhvata funkcionalnost, kvalitet koda, arhitekturu, testove i interfejse.

Individualni doprinos se prati kroz Git istoriju, pull request-ove, testove, dokumentaciju i odbranu.

# 17. Zaključak

Tim 20 je realizovao funkcionalnosti iz projektnih celina LAB-02 i LAB-06 u okviru zajedničke platforme za interaktivne laboratorijske vežbe.

LAB-02 obuhvata modelovanje metapodataka, validaciju, API, nastavnički interfejs, povezivanje sa skladištem i prikaz podataka u katalogu.

LAB-06 obuhvata modelovanje preduslova, sprečavanje neispravnih i cikličnih odnosa, bezbedno čuvanje podataka, API za upravljanje preduslovima, serversku procenu pristupa i korisnički prikaz nedostajućih preduslova.

Implementacija je organizovana kroz modularnu arhitekturu i definisane međumodulske ugovore. Funkcionalnosti su proveravane kroz domenske, frontend i integracione testove.

Individualni doprinosi članova tima dokumentovani su kroz GitHub pull request-ove i istoriju izmena.

Poznata ograničenja, posebno integracija stvarnih podataka o završenim laboratorijama i povezivanje provere preduslova sa pokretanjem pokušaja, navedena su eksplicitno kako bi dokumentacija verno predstavljala stanje implementacije.

Ovaj dokument predstavlja objedinjenu tehničku dokumentaciju Tima 20 za LAB-02 i LAB-06.