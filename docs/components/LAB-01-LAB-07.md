# LAB-01 / LAB-07: KT1 kostur modula Laboratories

**Grana:** `feature/LAB-01-skeleton`

**Dodeljeni zahtevi:** LAB-01 (trajni identitet laboratorije), LAB-07 (lokalizacija i pristupacne varijante).

## Odgovornosti i trenutno stanje

Ovaj dokument opisuje trenutno implementiran kostur. Ne predstavlja dokaz zavrsenog LAB-01 ili LAB-07.

- `Domain/Laboratory` cuva trajni `Id` i validiran `Title`. Konstruktor za novu laboratoriju generise `Guid` na serveru; konstruktor sa postojecim ID-jem namenjen je rekonstrukciji na serveru. Buduci API ne sme mapirati klijentski ID u taj konstruktor.
- `Rename()` cuva ID. Naslov je obavezan, normalizuje se uklanjanjem okolnih razmaka i ima najvise 200 znakova.
- `Application` definise lokalne portove `IIdentityContext`, `IAccessDecision` i poznate radnje `laboratory.list` i `laboratory.create`.
- `Api` sadrzi pocetne endpoint-e i serverski filter pristupa. Domen jos nije povezan sa endpoint-ima niti skladistem.
- `Infrastructure` sadrzi razvojne fake implementacije i implementacije koje odbijaju pristup van Development okruzenja.
- `LaboratoriesModule` registruje servise kroz `AddLaboratories` i rute kroz `MapLaboratories`, uz ocuvane registracije ostalih modula u `Program.cs`.
- `backend/Laboratories.Tests` je ukljucen u zajednicki `backend/SecurityLab.slnx`.

Nisu implementirani: stvarno kreiranje/citanje/preimenovanje preko API-ja, repozitorijum, veza sa kursom, revizije, prevodi, evaluator i frontend laboratorije. `Status`, `CreatedBy` i `CreatedAt` iz timskog plana takodje ostaju naredni korak domena.

## Dijagram arhitekture

Puna strelica oznacava postojecu vezu, isprekidana planiranu integraciju.

```mermaid
flowchart TB
  HOST["Platform.Api / Program.cs"] --> MOD["LaboratoriesModule"]
  MOD --> DI["AddLaboratories: registracija servisa"]
  MOD --> ROUTES["MapLaboratories: endpointi"]
  ROUTES --> FILTER["AccessCheckFilter"]
  FILTER --> ID["Lokalni IIdentityContext"]
  FILTER --> ACC["Lokalni IAccessDecision"]
  DI --> DEV["Development: FakeIdentityContext i FakeAccessDecision"]
  DI --> SAFE["Ostala okruzenja: AnonymousIdentityContext i DenyAllAccessDecision"]
  DEV --> ID
  DEV --> ACC
  SAFE --> ID
  SAFE --> ACC
  TEST["Laboratories.Tests"] --> DOMAIN["Domain / Laboratory"]
  TEST --> DEV
  ROUTES -.-> SVC["Buduci aplikacioni servis"]
  SVC -.-> DOMAIN
  SVC -.-> STORE["Buduci port repozitorijuma"]
  ID -.-> IDN["Planirani Identity adapter"]
  ACC -.-> ACCESS["Planirani Platform.Access adapter"]
```

Lokalni interfejsi su portovi ovog modula, a ne nove zamene za zajednicke ugovore. `Platform.Access.Contracts.IAccessDecision` koristi asinhroni `AccessRequest`; Identity ima odvojene ugovore za pozivaoca zahteva i za pronalazenje naloga. Potrebni su eksplicitni adapteri, mapiranje identifikatora i konteksta kursa. Samo podudaranje imena interfejsa nije integracija.

## DFD: trenutni zahtev i granica poverenja

```mermaid
flowchart LR
  CLIENT["Klijent / nepouzdana zona"] -->|"HTTP zahtev; u razvoju X-Test-User"| P1
  subgraph SERVER["Serverska granica poverenja"]
    P1["1. Procitaj identitet"] -->|"Identitet ili anonimno"| P2["2. Proveri poznatu radnju i dozvolu"]
    P2 -->|"Odbijeno"| DENY["401 ili 403"]
    P2 -->|"Dozvoljeno"| P3["3. Pocetni endpoint"]
    P3 -->|"GET"| LIST["200 i prazna lista"]
    P3 -->|"POST"| STUB["501: kreiranje jos nije implementirano"]
    P2 -->|"Odbijena radnja, korisnik i razlog"| LOG[("Serverski log")]
  end
  DENY --> CLIENT
  LIST --> CLIENT
  STUB --> CLIENT
```

Trenutno nema skladista laboratorija niti upisa u bazu; serverski log je jedino prikazano odrediste zapisa. Domen se proverava direktno kroz testove. U buducem toku aplikacioni servis posle autorizacije validira podatke, menja domen i upisuje kroz repozitorijum.

`X-Test-User` je simulacija, ne dokaz stvarnog identiteta: klijent moze sam poslati `marko:Teacher`. Fake prihvata sintakticki ispravan identifikator i poznatu ulogu, bez provere registra korisnika. Nepostojece ime sa poznatom ulogom zato nije dokazano odbijeno. Bez zaglavlja, sa neispravnim formatom ili nepoznatom ulogom identitet ostaje anoniman. Test `Decide_WhenUserIsUnknown_Denies` proverava anonimni subjekat, ne pretragu korisnickih naloga. Fake se registruje samo u Development okruzenju; van njega pristup laboratorijama se odbija.

## Granice prema drugim timovima

| Modul / zahtev | Vlasnistvo i dogovor za povezivanje |
| --- | --- |
| Tim 11, AUT-01 / AUT-06 | `Platform.Authoring` poseduje nacrte, njihove izmene i kopiranje sablona. LAB-01 poseduje trajni identitet laboratorije. Planirana veza nacrta sa `LaboratoryId` mora biti dogovorena sa timom 11; trenutno je nema. Ne uvoditi drugi authoring servis u LAB modul. |
| Tim 11, verzije i naslov | `LabDraft.Version` je kontrola konkurentnih izmena, ne broj objavljene revizije. Njihov naslov sadrzaja ima limit 120, a trenutni LAB naslov 200 znakova. Pre povezivanja dogovoriti jedinstvena pravila prenosa i izvor naslova; ne kopirati tekst automatski u dva nezavisna modela. |
| LAB-02, PR #43 | `Platform.LabMetadata.Laboratory` takodje sadrzi ID i preimenovanje. Pre integracije usaglasiti zajednicki model ili vezu metapodataka preko trajnog `LaboratoryId`; ne stvarati drugi identitet za istu laboratoriju. PR nije ukljucen u ovu granu. |
| LAB-06, PR #41 | Preduslovi treba da referenciraju trajni `LaboratoryId`. Ovaj modul ne preuzima proveru zavrsenosti i ciklusa. PR nije ukljucen u ovu granu. |
| Identity i Access | Koristiti njihove javne ugovore kroz adaptere. Razvojna globalna uloga nije zamena za proveru clanstva i prava nad konkretnim kursom/resursom. Ne menjati registracije drugih timova da bi fake laboratorije radio. |
| REV | Izdavanje broja i nepromenljivog snapshot-a pripada objavljivanju (REV-01). Eventualna minimalna revizija za KT1 mora biti jasno oznacena kao demonstraciona dok se ne dogovori zajednicki ugovor. |
| AUT-04, PR #44 | LAB-07 bira prevod dozvoljenog javnog sadrzaja. Ne preuzima kontrolu pristupa evaluator kljucevima. PR nije ukljucen u ovu granu. |
| LAB-07 | Buduci sr/en tekst referencira isti `RevisionId` i isti evaluator. Promena jezika ne stvara novu reviziju niti menja ocenjivanje. Implementacija jos ne postoji. |

Navedene granice su predlog integracije na osnovu postojeceg koda, a ne potvrda saglasnosti drugih timova. Njihovi fajlovi nisu menjani radi ove dokumentacije.

## Bezbednosne provere i ogranicenja

- Filter radi na serveru pre endpoint-a. Anonimni identitet dobija 401, nedozvoljena radnja 403.
- Nepoznata radnja se odbija; student ne moze da prodje proveru kreiranja, nastavnik moze da dodje do jos neimplementiranog POST-a (501).
- `LaboratoryTests` proverava generisanje ID-ja, ocuvanje ID-ja pri preimenovanju, prazne/preduge naslove, granicnu duzinu i ocuvanje stanja pri odbijenoj promeni.
- `LaboratoriesHttpTests` pokrece stvarni API host u memoriji: proverava 200/401/403/501, odbijanje neispravnog i visestrukog identitetskog zaglavlja, izolaciju identiteta izmedju zahteva i odbijanje test nastavnika u Production i Staging okruzenju. Host koristi postojece registracije modula; testovi ne zamenjuju LAB provere prava.
- Kontrola pristupa trenutno je razvojna simulacija, bez stvarne sesije, kursa, vlasnistva ili provere statusa naloga. Testovi tog stvarnog integracionog toka ostaju naredni korak.
- Putanja kostura je `/api/laboratories/`. Timski plan za API navodi `/api/labs`; kanonsku putanju treba usaglasiti pre dodavanja narednih endpoint-a i frontenda.

## Pokretanje i kratka demonstracija

Potreban je .NET SDK 10. Komande se pokrecu iz korena repozitorijuma. Za ovaj kostur nije potrebna baza laboratorija niti Docker. Ostali moduli mogu zahtevati svoju konfiguraciju.

```powershell
dotnet build backend/SecurityLab.slnx --configuration Release
dotnet test backend/SecurityLab.slnx --configuration Release --no-build

$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet run --project backend/Platform.Api/Platform.Api.csproj --no-launch-profile --urls http://localhost:5080
```

U drugom terminalu, uz slobodan port 5080:

```powershell
# Bez identiteta: 401
curl.exe -i http://localhost:5080/api/laboratories/

# Razvojni student cita pocetnu praznu listu: 200
curl.exe -i -H "X-Test-User: ana:Student" http://localhost:5080/api/laboratories/

# Razvojni student ne sme da kreira: 403
curl.exe -i -X POST -H "X-Test-User: ana:Student" http://localhost:5080/api/laboratories/

# Razvojni nastavnik prolazi proveru, ali kreiranje jos ne postoji: 501
curl.exe -i -X POST -H "X-Test-User: marko:Teacher" http://localhost:5080/api/laboratories/
```

### Izvrsena lokalna provera

Provera je izvrsena 3. novembra 2026. nad trenutnim lokalnim izmenama, u Development okruzenju, na `http://127.0.0.1:5080`, sa .NET SDK 10.0.403. API je pokrenut iz Release builda sa `--no-build --no-restore --no-launch-profile`. Koriscena je postojeca razvojna konfiguracija, bez `X-Stub-User` zaglavlja i bez konekcije sa bazom laboratorija. API je posle provere zaustavljen.

| Zahtev | X-Test-User | Dobijeno | Tumacenje |
| --- | --- | --- | --- |
| GET `/api/health` | nema | 200 | API je dostupan. |
| GET `/api/laboratories/` | nema | 401 | Anonimni zahtev je odbijen. |
| GET `/api/laboratories/` | `ana:Student` | 200, `[]` | Pocetni prikaz, bez podataka iz skladista. |
| POST `/api/laboratories/` | `ana:Student` | 403 | Student je odbijen na serveru. |
| POST `/api/laboratories/` | `marko:Teacher` | 501 | Provera prava prolazi, kreiranje nije implementirano. |
| GET `/api/laboratories/` | `ana:Unknown` | 401 | Nepoznata uloga je odbijena. |
| GET `/api/laboratories/` | `invalid` | 401 | Neispravan format identiteta je odbijen. |
| POST `/api/laboratories/` | `not-a-real-account:Teacher` | 501 | Potvrdjeno ogranicenje fake-a: ne proverava postojanje naloga. |

Frontend je proveren komandama `npm ci --no-audit --no-fund` i `npm run build` iz `frontend/`: TypeScript provera i Vite build su prosli. Ovo nije dokaz funkcionalnog LAB frontenda: taj deo jos nije implementiran, niti je radjena provera pristupacnosti u browseru.

HTTP provere su rucni lokalni smoke testovi, nisu automatizovani integracioni testovi niti GitHub CI rezultat. Zajednicki middleware drugih modula i njihova razvojna konfiguracija mogu uticati na zahteve u drugim okruzenjima.

## Konkretan predlog Identity/Access integracije

Ovo je predlog naredne izmene, jos nije implementiran niti usaglasen sa vlasnicima ugovora. Postojeci kod Identity/Access modula ostaje nepromenjen.

### Postojeci ugovori koje treba koristiti

| Potreba | Postojeci ugovor | Ogranicenje trenutnog stanja |
| --- | --- | --- |
| Identitet pozivaoca | `Platform.Identity.Interfaces.Sessions.IIdentityContext.Current`, implementacija `Platform.Identity.Services.Sessions.SessionIdentityContext` | Pozivalac se cita iz sesije koju proverava `SessionCheckMiddleware`; bez proverene sesije `Current` vraca `null`. Lokalni LAB `FakeIdentityContext` sa `X-Test-User` je zaseban razvojni adapter. |
| Postojanje i status naloga | `Platform.Identity.Interfaces.Accounts.IAccountStatusReader.FindAsync(Guid, CancellationToken)` | Implementacija `EfAccountStatusReader` registrovana je u `IdentityModule`. Proverava aktuelno stanje naloga iz serverskog skladista; za nepostojeci nalog vraca `null`. Status naloga se ne zakljucuje iz klijentskog zaglavlja. |
| Odluka o pristupu | `Platform.Access.Contracts.IAccessDecision.DecideAsync(AccessRequest, CancellationToken)` | Centralni servis vec odbija anonimnog/neaktivnog subjekta, nepoznatu radnju, nedostajucu politiku i gresku politike. |
| Kontekst zahteva | `AccessRequest(Subject, Action, Resource, CorrelationId)` | `SubjectRef` ima ID i status, bez uloge. `ResourceRef` ima samo tip i ID, bez posebnog `CourseId` polja. |
| Politika i registracija | `IAccessPolicy`, `InMemoryActionCatalog.Register`, `InMemoryAccessPolicyRegistry.Register` | Registracija ide jednom pri pokretanju, preko `AddAccessAction<TPolicy>` pre `AddAccessControl()` (kao `CreateAccountPolicy` u `Program.cs`); oba registra odbijaju duplikate. |

`IRequestSubjectResolver` trenutno koristi razvojni ID iz konfiguracije ili vraca anonimnog subjekta; ne daje ulogu niti proveru naloga. Zato se ne koristi kao dovoljan dokaz stvarnog identiteta. Takodje, sinhroni LAB port `Decide` ne treba povezivati sa asinhronim Access servisom preko `.Result` ili `.GetAwaiter().GetResult()`.

### Predlozene izmene samo unutar LAB modula

1. Dodati scoped adapter u LAB `Infrastructure` koji cita pozivaoca kroz Identity ugovor, zatim asinhrono proverava postojanje i status naloga. Prazan/nepoznat ID, neautentifikovana sesija ili nedostupan podatak ne smeju dati dozvolu. Status mapirati eksplicitno (`Active`, `Blocked`, `Archived`), bez cast-a izmedju enum-a i bez podrazumevanog `Active`.
2. Prevesti lokalni LAB port i filter na asinhroni tok i proslediti `HttpContext.RequestAborted`. Uloga iz klijentskog zaglavlja se ne prenosi u stvarnu politiku. Adapter poziva postojeci `Platform.Access.Contracts.IAccessDecision` sa korelacionim ID-jem iz `HttpContext.TraceIdentifier`.
3. Dodati LAB implementacije `IAccessPolicy` za `laboratory.list` i `laboratory.create`. Jednokratnu registraciju radnji/politika obaviti kroz LAB composition metodu posle `builder.Build()`, uz jednu dodatnu liniju u hostu. Ne menjati centralne Access registre, postojece politike ili njihove registracije.
4. Za listanje i kreiranje vezano za kurs koristiti `ResourceRef("course", courseId)` i serverski izvor clanstva. Za citanje/preimenovanje postojece laboratorije koristiti `ResourceRef("laboratory", laboratoryId)`; politika preko javnog porta pronalazi kurs i proverava prava. Klijent moze zahtevati ID kursa/resursa, ali server proverava da taj kontekst stvarno pripada resursu i pozivaocu.
5. Ako ugovor za clanstvo/kontekst kursa jos nije dostupan, LAB politika ostaje odbijajuca. Ne dozvoljavati svim korisnicima samo zato sto je nalog aktivan. Naziv i potpis porta za clanstvo usaglasiti sa Access/Course timom; postojeci ugovori nemaju taj podatak.
6. HTTP mapiranje: odsutan/neprihvatljiv identitet vraca 401; autentifikovan pozivalac bez dozvole 403. Detaljne Access razloge zadrzati na serveru. Gresku infrastrukture ne prikazivati kao uspesnu autorizaciju; bezbedan odgovor i eventualni 503 usaglasiti sa API pravilima.
7. Fake implementacije izdvojiti iza eksplicitne razvojne konfiguracije, uz zabranu njihovog ukljucivanja van Development okruzenja. Integracioni rezim nema automatski povratak na fake ako nedostaje pravi servis. Dok zavisnosti nisu dostupne, trenutni KT1 demo ostaje jasno oznacen kao simulacija.

Centralni Access servis je singleton. Registrovana politika ne sme direktno zadrzati scoped Identity/DbContext ili trenutni HTTP zahtev. Lifetime buduce politike i nacina pristupa clanstvo/resurs podacima treba usaglasiti sa Access timom pre implementacije; ukljuciti DI scope validation test. Ne menjati centralni servis u scoped niti koristiti root provider za scoped servise bez tog dogovora.

### Predlozeni tok posle integracije

```mermaid
flowchart LR
  REQ["HTTP zahtev"] --> CALLER["Identity: provereni pozivalac"]
  CALLER --> ACCOUNT["Identity: nalog i status"]
  ACCOUNT --> ADAPTER["Scoped LAB adapter"]
  ADAPTER --> ACCESS["Centralni IAccessDecision"]
  ACCESS --> POLICY["LAB politika za radnju"]
  POLICY --> CONTEXT["Serverski port: kurs, clanstvo i resurs"]
  POLICY --> RESULT["Dozvoli ili odbij"]
  RESULT --> ENDPOINT["LAB filter i endpoint"]
```

Sve veze u ovom dijagramu predstavljaju predlog, ne trenutno izvrsavanje.

### Kriterijumi pre ukljucivanja adaptera

- Identity tim potvrdi izvor pozivaoca, proveru sesije/statusa i obezbedi account lookup implementaciju ili dogovoreni ekvivalent.
- Access/Course tim potvrdi izvor clanstva, resource kontekst i lifetime politika. Bez tih podataka integracija ostaje odbijajuca.
- Automatizovani HTTP testovi dokazuju: anonimni/nepoznat nalog se odbija; blokiran/arhiviran nalog se odbija; student ne kreira; nastavnik dozvoljenog kursa moze; nastavnik drugog kursa ne moze; nepoznata radnja i nedostajuca politika se odbijaju.
- Dodatno proveriti: pokusaj slanja `X-Test-User` u integracionom rezimu ne daje privilegije, otkazivanje zahteva se propagira, nema dvostruke registracije radnji, DI scope validation prolazi i testovi drugih timova ostaju zeleni.
- Endpoint za stvarno kreiranje ima svoj pozitivan kriterijum (201 i serverski ID); danasnji 501 nije taj dokaz.

## Frontend i pristupacnost (LAB-07, stanje KT2)

**Autor dela:** Marija Krsmanovic / PR 45/2023 (GitHub: marijjak). Starija KT1 verzija: `LAB-07-frontend.md`.

**Odgovornost:** ekran laboratorija u `frontend/src/components/labs/` i pozivi ka serveru u `frontend/src/api/`. Frontend samo pomaze korisniku; prava i validaciju proverava server. Frontend nije bezbednosna granica.

| Panel | Ruta na serveru | Identitet | Stanje |
| --- | --- | --- | --- |
| Nova laboratorija (`CreateLabForm`, izbor kursa radi LAB-02) | `POST /api/laboratories/` | prava sesija (kolacic); `X-Test-User` samo ako je u razvoju izabran test korisnik | uradjeno |
| Promena naslova (`RenameLabForm`) | `PATCH /api/laboratories/{id}/title` | isto kao kreiranje | uradjeno |
| Prikaz po jeziku (`LabView`) | `GET /api/laboratories/{id}/content?lang=sr\|en` | prava sesija (kolacic), bez `X-Test-User` | uradjeno |
| Engleski prevod (`TranslationForm`) | `POST /api/laboratories/{id}/revisions/{revisionId}/translations` | prava sesija | uradjeno |
| Pretraga (`LabSearch`, LAB-05 tim) | `GET /api/laboratories/search` | kao LAB-01 | nije deo ovog zadatka |

**Kako je kod podeljen (jedna odgovornost po delu):**

- `api/labs.ts`: LAB-01 pozivi (`createLab`, `renameLab`), citanje LAB-07 sadrzaja (`getLabContent`) i prevod odgovora u ishod (`toFailure`). Ne baca izuzetke: svaka greska postaje vrednost (`invalid`, `unauthenticated`, `forbidden`, `notFound`...), isto kao Result obrazac na serveru.
- `api/labTranslations.ts`: samo dodavanje prevoda (`addTranslation`), sa posebnim ishodom `notDraft` za 409 `REVISION_NOT_DRAFT`.
- Komponente ne zovu `fetch` direktno; svaka forma radi jednu stvar. `messages.ts` je jedino mesto gde se ishod pretvara u poruku, `ResultMessage` jedino mesto gde se poruka prikazuje, `SignInPrompt` vodi na postojeci login ekran (IDN).
- Lazni sadrzaj (`fakeLabContent.ts`) se ukljucuje samo izricito (`VITE_LAB07_FAKE_CONTENT=true`) i u testovima glumi server.

```mermaid
flowchart LR
  subgraph FE["frontend/src (React)"]
    SEC["LabsSection<br/>samo slaze panele"]
    SEC --> CF["CreateLabForm"]
    SEC --> RF["RenameLabForm"]
    SEC --> LV["LabView<br/>sr/en"]
    SEC --> TF["TranslationForm"]
    SEC -.-> TU["TestUserPicker<br/>(FAKE, samo DEV, opciono;<br/>podrazumevano prava prijava)"]
    CF --> MSG["messages.ts + ResultMessage<br/>+ SignInPrompt"]
    RF --> MSG
    LV --> MSG
    TF --> MSG
    CF --> L["api/labs.ts"]
    RF --> L
    LV --> L
    TF --> T["api/labTranslations.ts"]
    T --> L
    L --> CS["auth/csrf.ts (US-15)"]
    T --> CS
  end
  L -->|"POST /, PATCH /{id}/title"| LAB01["LaboratoriesEndpoints<br/>LAB-01"]
  L -->|"GET /{id}/content?lang"| LOC["LabLocalizationEndpoints<br/>LAB-07"]
  T -->|"POST /{id}/revisions/{rev}/translations"| LOC
  LOC --> REV[("Objavljene revizije<br/>REV")]
  TU -.->|"X-Test-User samo kad server u razvoju<br/>izricito ukljuci test identitet"| LAB01
```

```mermaid
flowchart LR
  U["Nastavnik / student"] -->|"ID, naslov, jezik, prevod"| P1
  subgraph B["Browser - nepouzdana zona"]
    P1(("1 Unos i pomocna provera<br/>(samo pomoc)")) --> P2(("2 API sloj<br/>kolacic sesije + CSRF"))
    P5(("5 Prikaz kao TEKST<br/>bez HTML-a"))
  end
  P2 -->|"zahtev"| G
  subgraph S["Server - granica poverenja"]
    G(("3 Sesija i pravo<br/>401 / 403 / 404")) -->|"dozvoljeno"| V(("4 Validacija i slucaj upotrebe<br/>400 / 409"))
    V --> D[("Laboratorije, revizije, prevodi")]
  end
  G -->|"401, 403, 404"| P5
  V -->|"200 / 201 ili 400 / 409"| P5
  P5 -->|"poruka ili sadrzaj"| U
```

**Bezbednost i pristupacnost:**

- Sav tekst sa servera (naslov, opis, uputstvo, prevod) prikazuje se kao tekst; nigde nema `dangerouslySetInnerHTML` (SEC-05).
- Poruke o greskama su nase i fiksne: prevode se samo poznati kodovi (`INVALID_TITLE`, `INVALID_COURSE`, `INVALID_BODY`, `INVALID_LANGUAGE`...), tekst sa servera se ne prikazuje (OPS-07). Tudja i nepostojeca laboratorija daju istu poruku, kao i na serveru.
- LAB-07 pozivi ne salju `X-Test-User`; nose samo kolacic sesije. Izmene idu kroz `csrfFetch` (US-15).
- Klijent ne salje ID laboratorije, autora ni status; pri prevodu salje samo `en`, jer je srpski tekst deo revizije.
- Svako polje ima `label`, opisi su vezani preko `aria-describedby`, neispravno polje dobija `aria-invalid`, uspeh je `role="status"`, greska `role="alert"`, engleska polja i prikazan tekst imaju `lang`. Sve radi tastaturom (Tab, strelice, Enter), bez `tabindex` vecih od 0; fokus ima vidljiv okvir; kontrast je iznad 4.5:1.

**Negativni scenariji i testovi** (`frontend/src/components/labs/`):

| Scenario | Ocekivano | Test |
| --- | --- | --- |
| Naslov `<script>alert(1)</script>` | prikazan kao tekst, nista se ne izvrsava | `LabView.test.tsx` (SEC-05) |
| Bez prijave | 401, poruka i link na prijavu, bez sadrzaja | `LabView`, `RenameLabForm`, `TranslationForm` testovi |
| Tudja ili nepostojeca laboratorija | ista poruka 404 | `LabView.test.tsx`, `RenameLabForm.test.tsx` |
| Student menja naslov ili dodaje prevod | 403 sa servera | `RenameLabForm.test.tsx`, `TranslationForm.test.tsx` |
| Neispravan naslov, kurs, telo ili jezik | 400 sa nasom porukom, polje oznaceno | `labsApi.test.ts`, forme |
| Prevod objavljenoj reviziji | 409, jasna poruka | `labTranslationsApi.test.ts`, `TranslationForm.test.tsx` |
| LAB-07 zahtev | ide na `/content`, bez `X-Test-User` | `labsApi.test.ts`, `LabView.test.tsx` |
| Kreiranje i promena naslova bez test korisnika | samo kolacic sesije, bez `X-Test-User` | `labsApi.test.ts` |
| Prazna polja | nista se ne salje serveru | forme |

**Pokretanje i provera:**

```powershell
cd frontend
npm ci
npm test
npm run build
npm run dev   # http://localhost:5173, sekcija "Laboratorije i jezicke verzije"
```

Prikaz po jeziku i prevod traze prijavu na `/login` (IDN) i backend sa bazom; prikazuje se samo objavljena revizija, pa za demonstraciju treba laboratorija sa objavljenom revizijom (demo podaci: prijava i demo, Natasa). Bez servera: `VITE_LAB07_FAKE_CONTENT=true npm run dev`.

**Prava prijava:** svi LAB pozivi iz frontenda nose kolacic sesije (`credentials: 'same-origin'`). Podrazumevano ("Bez test korisnika") se `X-Test-User` ne salje, pa kreiranje i promena naslova rade sa pravom IDN sesijom cim je LAB-01 server cita (prijava i provera prava). `TestUserPicker` ostaje samo kao pomocni alat za razvoj: zaglavlje koje salje server uzima u obzir samo kad je test identitet u razvoju izricito ukljucen. Test `labsApi.test.ts` ("prava prijava, bez test korisnika") proverava da kreiranje i promena naslova tada nose samo kolacic.

## Dokazi rada i sledeci koraci

- Kod: `backend/Platform.Api/Modules/Laboratories/`, testovi: `backend/Laboratories.Tests/`.
- Zajednicki CI koristi `backend/SecurityLab.slnx`; LAB test projekat je sada ukljucen.
- Lokalna provera 3. novembra 2026, .NET SDK 10.0.403: `dotnet test backend/SecurityLab.slnx --configuration Release` je prosao. Izvrseno je 199 testova: Laboratories 31 (ukljucujuci 13 HTTP slucajeva), Authoring 55, Audit 71 i Platform.Tests 42; nema neuspesnih ili preskocenih testova. To je rezultat trenutnih lokalnih izmena, ne GitHub CI provere.
- Individualni doprinos prikazati stvarnim commit-ima/PR-om svakog clana. Ovaj dokument ne pripisuje nepotvrdjeno autorstvo.
- Pre push-a izvrsiti build/test, proveriti diff i dogovoriti preostale integracione ugovore. PR jos nije otvoren.
- Naredno: adapteri i HTTP testovi stvarnog identiteta i konteksta kursa, usaglasavanje modela sa LAB-02 i timom 11, repozitorijum, revizije i LAB-07 prevodi/pristupacnost.

## KT2: Skladiste i PostgreSQL (LAB-01, Gordana)

Detaljan opis: [LAB-01-storage.md](LAB-01-storage.md).

- **Ugovor:** `ILaboratoryRepository` je jedini ulaz u skladiste. Greske se ne bacaju kao izuzeci, nego se vraca `RepositoryResult` sa statusom `Ok`, `NotFound`, `DuplicateId` ili `InvalidInput`.
- **Dve implementacije:** `InMemoryLaboratoryRepository` (memorija) i `PostgresLaboratoryRepository` (adapter Tima 20, tabele `authoring.laboratories` i `authoring.lab_revisions`).
- **Testovi ugovora:** isti skup od 14 testova (`backend/Platform.Laboratories.IntegrationTests/Lab01Storage/`) prolazi nad obe implementacije, ukljucujuci kriterijum LAB-01: ID ostaje isti kroz revizije i promenu naslova. PostgreSQL deo radi nad privremenom bazom u Docker-u (Testcontainers); u CI-ju se izvrsava u proveri "REV-05 domain and persistence".
- **Revizije i REV (Tim 4):** zvanicni broj revizije daje REV pri objavi; LAB-01 brojac je interni dokaz trajnog ID-a. Oba koriste isti `LaboratoryId`, bez izmene koda u bilo kom modulu.

Pokretanje (potreban pokrenut Docker Desktop):

```powershell
dotnet test backend/Platform.Laboratories.IntegrationTests/Platform.Laboratories.IntegrationTests.csproj --filter "Category=LAB-01"
```

### Arhitektura skladista sa PostgreSQL-om

Puna strelica: postojeca veza u kodu. Isprekidana: koristi se samo u testovima.

```mermaid
flowchart LR
  SVC["LaboratoryService (LAB-01 API)"] --> REPO[["ILaboratoryRepository"]]
  REPO --> MEM["InMemoryLaboratoryRepository"]
  REPO --> PGR["PostgresLaboratoryRepository (Tim 20)"]
  PGR --> STORE["PostgresLaboratoryStore"]
  STORE --> CTX["LaboratoryDbContext (migracije Tima 20)"]
  CTX --> DB[("PostgreSQL, sema authoring: laboratories, lab_revisions")]
  CONTRACT["Testovi ugovora (Lab01Storage)"] -.-> MEM
  CONTRACT -.-> PGR
  CONTRACT -.->|"privremena baza (Testcontainers)"| DB
```

Koja implementacija radi u aplikaciji bira se konfiguracijom: sa `ConnectionStrings:Authoring` koristi se PostgreSQL, bez nje u Development okruzenju memorija, a van Development-a `UnavailableLaboratoryRepository` (bez tihog upisa u memoriju).

### DFD skladista sa granicom poverenja

```mermaid
flowchart LR
  C["Klijent (nepouzdana zona)"] -->|"HTTP zahtev"| P1
  subgraph S["Server: granica poverenja"]
    P1["1. Identitet i provera prava"] -->|"odbijeno"| X["401 / 403, skladiste se ne poziva"]
    P1 -->|"dozvoljeno"| P2["2. LaboratoryService"]
    P2 -->|"laboratorija, izmena, nova revizija"| P3["3. ILaboratoryRepository"]
    P3 -->|"SQL preko EF Core, parametri"| D1[("authoring.laboratories")]
    P3 -->|"sledeci broj u transakciji"| D2[("authoring.lab_revisions")]
    D1 -->|"red po ID-u"| P3
    D2 -->|"revizije po broju"| P3
    P3 -->|"RepositoryResult: Ok / NotFound / DuplicateId / InvalidInput"| P2
  end
  P2 -->|"odgovor bez internih detalja baze"| C
  X --> C
```

Klijent nikad ne bira ID laboratorije ni broj revizije; oba dodeljuje server. Lozinka baze je samo u lokalnom `.env` / konfiguraciji, nikad u Git-u. Baza slusa samo na `127.0.0.1`.

### Pokretanje sa bazom (docker compose)

Za testove ugovora nista od ovoga nije potrebno: oni sami podizu i brisu privremenu bazu. Za rucno pokretanje aplikacije sa PostgreSQL skladistem:

```powershell
# 1) lokalna konfiguracija (ne ide u Git); zameniti CHANGE_ME vrednosti
copy .env.example .env

# 2) podici bazu i proveriti da je zdrava
docker compose up -d db
docker compose ps

# 3) API koristi PostgreSQL skladiste kada postoji connection string (vrednosti iz .env)
$env:ConnectionStrings__Authoring = "Host=127.0.0.1;Port=5432;Database=<POSTGRES_DB>;Username=<POSTGRES_USER>;Password=<POSTGRES_PASSWORD>"

# 4) zaustavljanje (dodati -v za brisanje podataka)
docker compose down
```

Semu `authoring` kreiraju migracije `LaboratoryDbContext` (Tim 20, `Platform.LaboratoryPersistence`). Testovi ugovora ih primenjuju sami nad privremenom bazom.

**Poznato ogranicenje (istovremene revizije u PostgreSQL-u):** provereno je da 10 istovremenih zahteva za reviziju iste laboratorije ne moze da dobije dupli broj, jer `PostgresLaboratoryStore` (Tim 20) broj dodeljuje u serijalizovanoj transakciji uz jedinstveni indeks `(laboratory_id, number)`. Zahtev koji izgubi trku medjutim ne dobija rezultat, nego PostgreSQL gresku serijalizacije (`40001`) koja se propusta kao izuzetak, bez ponovnog pokusaja. Integritet je sacuvan, ali takav zahtev ne uspeva. Ispravka (ponovni pokusaj ili `RepositoryResult` za konflikt) pripada vlasniku adaptera (Tim 20) i prijavljena im je; LAB-01 kod se ne menja. Test istovremenih revizija za PostgreSQL bice dodat u ugovor kada ispravka bude u `main`-u. U memoriji isti scenario pokriva `ConcurrentRevisions_GetUniqueConsecutiveNumbers` (`Laboratories.Tests`).
