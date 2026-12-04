
# ACC-01 | Component Architecture Diagram

Dijagram prikazuje arhitekturu ACC-01 frontenda nakon završnog
KT2 usklađivanja, zajedničke bezbjednosne mehanizme platforme,
backend slojeve i PostgreSQL bazu podataka.

```mermaid
flowchart LR
    USER([Korisnik])

    subgraph FRONTEND["React / TypeScript frontend — ACC-01"]
        direction TB

        APP["App.tsx"]
        PAGE["CoursesPage.tsx"]
        WORKSPACE["CoursesWorkspace"]
        LIST["CourseList.tsx"]
        CARD["CourseCard.tsx"]
        FORM["CourseForm.tsx"]
        DIALOG["ArchiveCourseDialog.tsx"]
        RULES["courseRules.ts"]
        TYPES["types/course.ts"]
        CSS["CoursesPage.css"]
        STATE[("React state")]
        COURSE_API["api/courses.ts"]

        APP -->|Navigacija| PAGE
        PAGE -->|Prijavljeni korisnik| WORKSPACE

        WORKSPACE -->|Prikaz liste| LIST
        LIST -->|Podaci kursa| CARD

        WORKSPACE -->|Kreiranje kursa| FORM
        WORKSPACE -->|Potvrda arhiviranja| DIALOG

        FORM -->|Validacija i normalizacija| RULES

        WORKSPACE -->|Upravljanje stanjem| STATE
        WORKSPACE -->|API operacije| COURSE_API

        WORKSPACE -.->|Tipovi podataka| TYPES
        FORM -.-> TYPES
        CARD -.-> TYPES
        COURSE_API -.-> TYPES

        PAGE -.->|Izolovani stilovi| CSS
    end

    subgraph SHARED["Zajednicki frontend mehanizmi"]
        direction TB

        AUTH["AuthContext"]
        ACTION["useTeam21Action"]
        HTTP["team21Http.ts"]
        RESULT["Team21Result"]
        REQUEST["AuthContext.request"]
        FETCH["apiFetch"]
        CSRF["csrfFetch"]

        AUTH -->|Autentifikovani zahtjevi| REQUEST
        REQUEST --> FETCH
        REQUEST --> CSRF

        HTTP -->|Obrada odgovora| RESULT
        HTTP -->|Send apstrakcija| REQUEST
    end

    subgraph BACKEND["ASP.NET Core / Team21 ACC-01"]
        direction TB

        API["Courses API"]
        SECURITY["Autentifikacija i autorizacija"]
        SERVICE["Course application service"]
        VALIDATION["Serverska validacija"]
        CONTEXT["CoursesDbContext"]

        API -->|Provjera pristupa| SECURITY
        API -->|Obrada zahtjeva| SERVICE
        SERVICE -->|Validacija| VALIDATION
        SERVICE -->|Pristup podacima| CONTEXT
    end

    DB[("PostgreSQL")]

    USER -->|Interakcija| APP

    PAGE -->|Provjera sesije| AUTH
    WORKSPACE -->|Koordinacija operacija| ACTION
    COURSE_API -->|HTTP transport| HTTP

    FETCH -->|GET / HTTP| API
    CSRF -->|POST / CSRF zastita| API

    CONTEXT -->|SQL| DB

    style FRONTEND fill:#edf5ff,stroke:#9ebde9,color:#24476a
    style SHARED fill:#f3e9ff,stroke:#c9a9ed,color:#4c3575
    style BACKEND fill:#effaf3,stroke:#a4d3b7,color:#286b4b

    style STATE fill:#f3e9ff,stroke:#c9a9ed,color:#4c3575
    style DB fill:#fff3de,stroke:#e4b357,color:#775117

    style PAGE fill:#d6e8ff,stroke:#84b4f3,color:#24476a
    style WORKSPACE fill:#d6e8ff,stroke:#84b4f3,color:#24476a
    style COURSE_API fill:#d6e8ff,stroke:#84b4f3,color:#24476a

    style DIALOG fill:#dcfce7,stroke:#86c99b,color:#166534
    style FORM fill:#dcfce7,stroke:#86c99b,color:#166534

    style SECURITY fill:#fff3de,stroke:#e4b357,color:#775117
    style VALIDATION fill:#fff3de,stroke:#e4b357,color:#775117
```

**Napomena:** ACC-01 frontend koristi zajedničke mehanizme
autentifikacije, HTTP komunikacije, CSRF zaštite i obrade
rezultata. Backend predstavlja autoritativni izvor podataka
i odgovoran je za autorizaciju i serversku validaciju.

Lokalno React stanje služi za prikaz podataka i upravljanje
korisničkim interfejsom, a ne za trajno čuvanje kurseva.

Backend slojevi prikazani su na konceptualnom nivou.
