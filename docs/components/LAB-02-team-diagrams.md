# LAB-02 — timski dijagrami (Tim 20)

Ovaj fajl prikazuje ceo tok LAB-02: model i validaciju metapodataka, perzistenciju, nastavničku formu, API metapodataka, katalog i njegov korisnički interfejs. Ne zamenjuje lični opis Osobe 6 u [LAB-02-frontend.md](LAB-02-frontend.md) i ne obuhvata LAB-06, koji ima zaseban dokument.

**Osnova za status:** `main` u trenutku pregleda (`13dae720`). Puna linija označava kod prisutan u `main`; isprekidana linija označava rad na grani/PR-u ili integraciju koja još nije potvrđena u tom `main`.

## Dijagram arhitekture

```mermaid
flowchart LR
  subgraph CLIENT["React / TypeScript — nepouzdana zona"]
    TEACHER[Nastavnik]
    STUDENT[Student]
    FORM[TeacherMetadataForm<br/>Osoba 6: unos i izmena]
    CATALOG_UI[LabSearch / prikaz kataloga<br/>Osoba 7: kartice i filteri]
    FORM_CLIENT[api/labs.ts + api/labMetadata.ts]
    CATALOG_CLIENT[api/labs.ts: pretraga i filteri]
    TEACHER --> FORM --> FORM_CLIENT
    STUDENT --> CATALOG_UI --> CATALOG_CLIENT
  end

  subgraph API["Platform.Api — serverska zona"]
    ACCESS[Identitet, autorizacija<br/>i provera prava]
    LAB01[LAB-01 Laboratories API<br/>POST title + courseId<br/>PATCH naziv]
    META_API[LAB-02 Metadata API<br/>POST/GET/PATCH metapodataka<br/>GET je zaštićen nacrt]
    CATALOG_API[LAB-05 katalog / detalji<br/>CatalogVisibilityPolicy]
    SEARCH_API[LAB-05 pretraga i filteri<br/>/api/laboratories/search<br/>/search/filters — grana]
    VISIBILITY[Provera vidljivosti svake laboratorije]
    LAB01_REPO[ILaboratoryRepository]
    INMEM[InMemoryLaboratoryRepository<br/>registrovan u main]
    PG_REPO[PostgresLaboratoryRepository<br/>adapter postoji; nije podrazumevani]
    ACCESS --> LAB01
    LAB01 --> LAB01_REPO --> INMEM
    LAB01_REPO -.-> PG_REPO
    ACCESS -.-> META_API
    ACCESS -.-> CATALOG_API
    ACCESS -.-> SEARCH_API
    CATALOG_API -.-> VISIBILITY
    SEARCH_API -.-> VISIBILITY
  end

  subgraph DOMAIN["LAB-02 domen i ugovori"]
    MODEL[LaboratoryMetadata<br/>ID reference na LAB-01, cilj,<br/>težina, tip, oznake — main]
    VALIDATOR[LaboratoryMetadataValidator<br/>serverska validacija — main]
    API_REPO[ILaboratoryMetadataRepository<br/>InMemory u Development; persistent adapter kad je konfigurisan]
    STORE_CONTRACT[ILaboratoryMetadataStore<br/>ugovor perzistencije — main]
    META_API -.-> VALIDATOR --> MODEL
    META_API -.-> API_REPO
    API_REPO -->|PersistentMetadataRepository adapter| STORE_CONTRACT
  end

  subgraph PERSISTENCE["LAB-02 perzistencija"]
    LAB_STORE[ILaboratoryStore]
    PGSTORE[PostgresLaboratoryStore<br/>čita i upisuje metapodatke — main]
    DB[(authoring.laboratories<br/>title/status + cilj/težina/tip/oznake)]
    STORE_CONTRACT --> PGSTORE
    LAB_STORE --> PGSTORE
    PGSTORE --> DB
    PG_REPO --> LAB_STORE
  end

  FORM_CLIENT -->|GET kursevi; POST title + courseId; PATCH naziv| ACCESS
  FORM_CLIENT -->|POST/GET/PATCH metapodataka nacrta| ACCESS
  CATALOG_CLIENT -.->|pretraga i filteri| ACCESS
  CATALOG_CLIENT -.->|detalji laboratorije| ACCESS
  DB -.->|zapisi za proveru| VISIBILITY
  VISIBILITY -.->|samo dozvoljeni zapisi| CATALOG_CLIENT
  META_API -.->|greške polja / uspeh| FORM_CLIENT
  CATALOG_API -.->|samo vidljivi detalji| CATALOG_CLIENT
  META_API -.->|nacrt za nastavnika ili 404| FORM_CLIENT
  SEARCH_API -.->|kartice i opcije filtera| CATALOG_CLIENT
```

**Napomena o ugovorima:** `LaboratoryMetadata` ne poseduje naziv niti novi ID. Naziv i identitet laboratorije pripadaju LAB-01; LAB-02 metapodaci koriste postojeći `LaboratoryId`. `PersistentMetadataRepository` povezuje API ugovor `ILaboratoryMetadataRepository` sa perzistencionim ugovorom `ILaboratoryMetadataStore`; `MetadataCatalogStore` izlaže metapodatke katalogu. U lokalnom Development režimu koristi se memorijsko skladište, a PostgreSQL putanja zavisi od konfiguracije konekcije.

## Dijagram toka podataka (DFD)

DFD je ažuriran za KT2, Osoba 5, prema kodu posle usklađivanja sa `origin/main` (`4211d167`). Prethodni dijagram arhitekture iznad ostaje zaseban, stariji pregled; njegove oznake statusa ne određuju status ovog DFD-a. Prikazani su postojeći tokovi; konkretno skladište bira konfiguracija, a ne korisnik. Pretraga, vidljivost i preduslovi pripadaju drugim delovima sistema i ovde se samo koriste.

```mermaid
flowchart LR
  USER["Student ili nastavnik"]
  UI["Pregledač / klijent kataloga<br/>nepouzdana zona"]
  USER -->|"zahtev za spisak ili ID laboratorije"| UI

  subgraph SERVER["Granica poverenja: Platform.Api"]
    AUTH["Centralna autorizacija: CatalogReadPolicy<br/>validna aktivna sesija i aktivan nalog"]
    LIST["GET /api/catalog/<br/>spisak laboratorija"]
    DETAIL["GET /api/catalog/{id}<br/>detalji laboratorije"]
    SERVICE["CatalogService<br/>povezivanje po istom LaboratoryId"]
    LABS["ILaboratoryRepository<br/>ID, naziv i status"]
    META["ILaboratoryMetadataStore<br/>cilj, težina, tip i oznake"]
    VIS["ILabPublicContentReader + ICourseMembership<br/>postojeći CatalogVisibilityPolicy"]
    RESULT["Samo dozvoljeni metapodaci<br/>title, objective, difficulty, type, tags"]
    EDIT["API metapodataka osobe 4<br/>autorizacija i validacija"]
    REPO["ILaboratoryMetadataRepository"]
    AUTH --> LIST
    AUTH --> DETAIL
    LIST --> SERVICE
    SERVICE --> LABS
    SERVICE --> META
    LIST -->|"provera svake laboratorije pre odgovora"| VIS
    DETAIL -->|"provera vidljivosti pre čitanja metapodataka"| VIS
    VIS -->|"dozvoljeni detalji"| SERVICE
    SERVICE -->|"kandidati za spisak / dozvoljeni detalji"| RESULT
    VIS -->|"iz spiska se izostavlja nedozvoljeni ID"| RESULT
    EDIT --> REPO
  end

  subgraph STORAGE["Granica skladišta"]
    DB[("PostgreSQL authoring.laboratories<br/>ConnectionStrings:Authoring je podešen")]
    MEMORY[("Razvojna memorijska skladišta<br/>Development bez Authoring konekcije")]
  end

  UI -->|"HTTP zahtev + session cookie; kriterijumi samo za spisak"| AUTH
  AUTH -->|"401/403: odbijen pristup"| UI
  LABS -->|"PostgresLaboratoryRepository → ILaboratoryStore"| DB
  META -->|"PostgresLaboratoryStore.ReadMetadataAsync"| DB
  REPO -->|"PersistentMetadataRepository → isti store"| DB
  LABS -->|"InMemoryLaboratoryRepository"| MEMORY
  REPO -->|"InMemoryLaboratoryMetadataRepository"| MEMORY
  META -->|"MetadataCatalogStore → isti metadata repozitorijum"| MEMORY
  RESULT -->|"200: spisak ili detalji, bez nedozvoljenih zapisa"| UI
  DETAIL -->|"404: nepostojeća ili nedozvoljena laboratorija / bez metapodataka"| UI
  SERVICE -->|"neispravni podaci / nedostupno skladište: generički 503"| UI
```

**Pravila toka:** naziv dolazi iz LAB-01 laboratorije, a ostala četiri polja iz metapodataka vezanih za isti ID. Podaci javnog sadržaja služe za proveru vidljivosti, ne kao zamena za sačuvane metapodatke. Nastavnik kursa može videti i nacrt; student kursa vidi samo objavljene laboratorije. Postojeće politike se ne menjaju. Pri spisku `CatalogService` prvo čita kandidate, a endpoint ih proverava pre slanja klijentu; kod detalja vidljivost se proverava pre čitanja kataloških metapodataka. Nepostojeći i nedozvoljeni detalji daju 404. Katalog ne vraća evaluatorski ključ niti studentske odgovore.

U PostgreSQL režimu API za izmenu i katalog koriste isti `PostgresLaboratoryStore`. U razvojnom memorijskom režimu `MetadataCatalogStore` čita isti repozitorijum u koji nastavnički API upisuje. Bez registrovanog metadata skladišta rute kataloga se ne uključuju. DFD ne tvrdi da je baza proverena samo zato što postoji njen kod; izvršavanje integracionih testova je poseban dokaz.

Dopuna toka čitanja: detalji posle provere vidljivosti koriste `GetLaboratoryAsync(id)`, bez učitavanja celog kataloga. `CatalogReadResult<T>` razlikuje odsustvo metapodataka od neispravnih sačuvanih podataka i nedostupnosti skladišta. Očekivane infrastrukturne greške kataloških zavisnosti takođe se prevode u generički 503; odgovor ne sadrži detalje baze. Pravila vidljivosti i uspešni odgovori nisu promenjeni.

## Stanje i preostalo usaglašavanje

- **U `main`:** LAB-02 model, validator, metadata API, `ILaboratoryMetadataStore`, PostgreSQL store i LAB-01 identitet/naziv laboratorije. API sloj koristi adapter `PersistentMetadataRepository` kada je PostgreSQL konfigurisan, a razvojno memorijsko skladište lokalno.
- **LAB-02 tok u ovoj grani:** nastavnik bira aktivni kurs; server proverava članstvo; forma kreira laboratoriju, čuva metapodatke i koristi zaštićeni metadata GET za učitavanje nacrta.
- **Tok kataloga:** student koristi zasebni javni katalog i politiku vidljivosti; katalog nije izvor podataka za nastavničku izmenu.
- **Perzistencija:** lokalni razvoj koristi memorijska skladišta; trajno čuvanje koristi adaptere ka PostgreSQL skladištu kada su konekcije konfigurisane.
