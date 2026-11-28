# ACC-05 i ACC-08 — komponenta autorizacije

| Stavka | Vrednost |
|---|---|
| Tim | Tim 3 |
| Zahtevi | ACC-05, ACC-08 |
| Status | ACC-05 implementirano; ACC-08 u fazi implementacije|
| Projekat | `backend/Platform.Access` |
| Studenti | PR 1/2023 Živanović Jovana<br>PR 16/2023 Musli Danijel<br>PR 18/2023 Spasić Veljko<br>PR 30/2023 Pavlović Sara<br>PR 32/2023 Stanković Pavle<br>PR 53/2023 Matić Željana<br>PR 60/2023 Todorović Nikolina |

## Ugovor za druge module

Drugi moduli pozivaju samo javni ugovor:

```csharp
ValueTask<AccessDecision> DecideAsync(
    AccessRequest request,
    CancellationToken cancellationToken = default);
```

`Allow` je dozvoljen samo kada registrovana politika eksplicitno vrati uspeh. Svaki drugi ishod je `Deny`. Pozivalac ne sme grešku, nedostajući podatak ili nepoznatu akciju tretirati kao dozvolu.

Ugovor trenutno obuhvata:

- `SubjectRef` — identitet, stanje naloga i serverski utvrđena sistemska uloga;
- `ResourceRef` — tip i identifikator resursa;
- `AccessRequest` — subjekt, akcija, resurs i korelacioni ID;
- `AccessDecision` — ishod, razlog, politika, verzija i korelacioni ID;
- `IActionCatalog` i `IAccessPolicyRegistry` — granice katalog/registar;
  `IAccessAuditWriter` — ugovor za Access audit adapter.
- `IMembershipReader`, `IResourceDescriptorResolver` i `IResourceOwnershipResolver` — server-side izvori za G6.
- `IResourceAttributeResolver`, `IElevatedGrantReader` i `TimeProvider` — izvori resursa, grantova i vremena za snapshot.
- `IAccessSubjectProvider` — server-side izvor subjekta za ASP.NET middleware.

`IActionCatalog` izlaže tipizovane `ActionDefinition` zapise.

### Trenutni katalog akcija

| Akcija | Scope | Tip resursa | Privilegovana |
|---|---|---|---|
| `public.info.read` | `Public` | — | Ne |
| `public.catalog.read` | `Public` | — | Ne |
| `lab.read` | `Course` | `laboratory` | Ne |
| `lab.draft.manage` | `Course` | `laboratory` | Ne |
| `lab.revision.publish` | `Course` | `laboratory` | Da |
| `lab.criteria.hidden.read` | `Course` | `laboratory` | Ne |
| `assignment.manage` | `Course` | `assignment` | Ne |
| `assignment.read.own` | `Course` | `assignment` | Ne |
| `course.read` | `Authenticated` | — | Ne |
| `course.create` | `Authenticated` | — | Da |
| `course.archive` | `Authenticated` | — | Da |
| `group.read` | `Authenticated` | — | Ne |
| `group.create` | `Authenticated` | — | Da |
| `group.member.add` | `Authenticated` | — | Da |
| `group.member.remove` | `Authenticated` | — | Da |
| `material.read` | `Authenticated` | — | Ne |
| `attempt.create` | `Course` | `assignment` | Ne |
| `attempt.read` | `Course` | `attempt` | Ne |
| `attempt.submit` | `Course` | `attempt` | Ne |
| `attempt.read.course` | `Course` | `attempt` | Ne |
| `attempt.review` | `Course` | `attempt` | Da |
| `account.status.change` | `System` | — | Da |
| `system.config.manage` | `System` | — | Da |
| `results.sensitive.read` | `Course` | `attempt` | Da |
| `evaluation.task.process` | `System` | — | Ne |
| `audit.events.read` | `Course` | `course` | Ne |

## Pravilo registracije akcija

`Platform.Access` poseduje centralni, verzionisani katalog dozvoljenih akcija.
Osnovne akcije se definišu u `AccessActions`. Dodatna akcija i njena politika
mogu se registrovati samo kroz javni composition API, pre `Build()`:

```csharp
services.AddAccessAction<MyPolicy>(
    new ActionDefinition("module.record.read", ActionScope.Course, "record", false));
```

Za politiku koja implementira već poznatu centralnu akciju koristi se
`AddAccessPolicy<TPolicy>(actionId)`, npr.
`services.AddAccessPolicy<CourseAuditReadPolicy>("audit.events.read")`.
Poziv se radi u composition fazi, pre `Build()`. Hook odbija duplikate,
nepoznate akcije i nesingleton registraciju politike. Nove akcije se dodaju uz
eksplicitnu `ActionDefinition` kroz `AddAccessAction<TPolicy>(definition)`;
njihovo uvođenje zahteva code review centralnog ugovora. Nepoznata akcija daje
`UnknownAction`, a akcija bez politike `NoPolicy`.

API dodaje identitetske, Authoring i Revision akcije/politike kroz ovaj ugovor
pre `Build()`. DI kreirani katalog i registar se zamrzavaju pri sastavljanju
kompozicije, pre nego što se mogu koristiti nakon izgradnje hosta. Registracija
akcija ili politika preko konkretnih runtime registry-ja nije podržana.

API host zahteva potpunu pokrivenost politika za sve akcije koje se mogu
koristiti. Jedine izuzetke eksplicitno navodi `ActionsWithoutPolicy`; oni ostaju
bez politike i zato se i dalje odbijaju (`NoPolicy`). Trenutni izuzeci su
`public.catalog.read`, `system.config.manage`, `results.sensitive.read` i
`evaluation.task.process`. Za `account.status.change` Identity registruje
`AccountStatusChangePolicy`. `public.info.read` takođe ima registrovanu politiku.
[API izuzeci](../../backend/Platform.Api/Program.cs) · [Identity registracija](../../backend/Platform.Api/Security/IdentityAccess/IdentitySessionAccessRegistration.cs)
`ActionScope.Unknown` i nevažeći resource type odbacuju se prilikom validacije.
Resource type je case-sensitive ASCII obrazac `[a-z][a-z0-9-]{0,63}`; isti
validator koriste katalog i ASP.NET endpoint metadata.

Politike su singleton-i jer su i decision engine i registry singleton-i.
Zato politika, kao i svi servisi koje ona koristi, mora biti thread-safe i ne
sme zavisiti od scoped servisa (`DbContext`, request context i slično). API host
uključuje `ValidateScopes` i `ValidateOnBuild`, tako da captive scoped
zavisnost sprečava host da se pokrene. Hostovi koji ugrađuju `Platform.Access`
moraju uključiti iste DI validacije. Access ne kreira poseban scope po odluci:
caller, subject, resource i svi podaci specifični za zahtev moraju biti
izračunati server-side i prosleđeni kroz `AccessRequest`. Politika ne sme
očekivati da ima pristup HTTP request scope-u. Ako je potrebna scoped
zavisnost, to je blokada za integraciju: ne sme se registrovati politika dok
se lifetime ugovor centralnog Access engine-a ne promeni kroz odobrenu izmenu.

Dodavanje akcije obuhvata:

1. definiciju ID-a u `AccessActions` za centralne akcije, ili composition
   registraciju za dodatnu akciju;
2. deklaraciju scope-a, tipa resursa i privilegovanosti;
3. proveru kompletnosti, validnosti i jedinstvenosti kataloga;
4. pripadajuću politiku i testove u modulu koji akciju koristi.

Centralni katalog je nameran izbor za početnu verziju: omogućava pregled cele
authorization površine kroz code review i sprečava da pojedinačni moduli
samostalno uvedu preširoku ili nekonzistentnu dozvolu.

Podaci o identitetu, ulozi, članstvu i vlasništvu moraju doći sa servera, ne iz headera, tela ili query stringa klijentskog zahteva.

### Audit događaji

`audit.events.read` je centralna akcija sa `Course` scope-om i resource type-om
`course`. Resurs za odluku je tačno jedan kurs, oblika `Course/{courseId}`:

- resource type je malo-slovni, case-sensitive `"course"`;
- resource ID je ID kursa u kanonskom `Guid` `D` formatu, npr.
  `ResourceRef("course", courseId.ToString("D"))`;
- `courseId` mora biti utvrđen i validiran server-side iz kursa koji se čita;
  klijentski header/body/query ne predstavljaju izvor identiteta, članstva ili
  vlasništva;
- `attempt`, `account` ili drugi tip resursa ne važe za ovu akciju, niti se
  sme koristiti globalni resurs bez ID-ja kursa.

Ne postoji implicitni globalni ni administratorski pristup. Audit modul
registruje konkretnu politiku kroz `AddAccessPolicy<TPolicy>("audit.events.read")`.
Dok politika nije registrovana, zahtev se odbija sa `NoPolicy`;
`Platform.Access` ne implementira niti referencira Audit politiku.
Membership/delegation status, uključujući istek i opoziv, ostaje garancija
vlasnika stvarnog `IMembershipReader` adaptera.

## Implementacija

Host registruje akcije, politike i kontekstualna pravila pre `AddAccessControl()`.
`UseRouting()` i postavljanje korelacije prethode Access middleware-u. CSRF
provera i sesijske provere za Identity, Catalog i Authoring mogu završiti
zahtev pre Access-a. Za druge rute na kojima je registrovana, sesijska
provera može se izvršiti kasnije. Access subjekt dolazi iz lanca server-side
providera opisanog u DFD-u 2.
[API kompozicija i pipeline](../../backend/Platform.Api/Program.cs)

Auth login/logout i health su eksplicitno javne rute. `/api/auth/me` je javna
samo za centralni Access sloj, ali i dalje zahteva validnu sesiju kroz
`SessionCheckMiddleware`. Administratorske, kreiranje naloga, Authoring i
Revision rute koriste `RequireAccess`. Legacy delegation marker nikada ne
dozvoljava prolaz; rute sa markerom, bez zahteva ili sa više/konfliktnim
zahtevima se odbijaju. Odbijanja pre evaluacije politike se takođe šalju na
audit.

Engine prvo proverava akciju iz kataloga, scope i tip resursa, zatim subjekt
i stanje naloga za sve akcije osim `Public`. Nedostajuća politika daje
`NoPolicy`. Bool odbijanje daje `PolicyDenied`, a strukturisana politika
može davati konkretnije razloge kao što su `MissingAttribute`,
`ContextMismatch` i `NotPermitted`. Neodređen ishod postaje Deny. Nevažeći
ishod, kvar ili timeout evaluacije daju `PolicyError`. Samo eksplicitni
permit daje `Allow`.

Ugrađene kursne akcije prvo prolaze proveru uloge (G6), zatim učitavanje
snapshota i proveru opsega i vlasništva (G7). Ako je skup kontekstualnih
pravila registrovan, sledi G8. Bez skupa se vraća rezultat G7. Zbog toga
host mora da registruje G8 pravila za svaku akciju kojoj su potrebna.
Startup provera pokrivenosti politika ne proverava da li su ti skupovi prisutni.

API šalje Access odbijanja kroz `CentralAccessAuditWriter` do
`ITrustedAuditWriter`. Audit koristi `AccessDecision.CorrelationId`, uključujući
vrednost koju je engine normalizovao ili generisao. Samo odsutan subjekt se
mapira na `Anonymous`; subjekt sa ID-em koji nije neprazan GUID se ne upisuje i
aktivira alarm `access.audit.lost`. Nevalidna opcionalna `action`, `policyId` i
`policyVersion` vrednost se izostavlja iz audit detalja.

Audit u engine-u i pre-decision middleware denial-u koristi nezavisan
`CancellationTokenSource` sa istim `AccessDecisionOptions.AuditTimeout`; token
nije povezan sa `HttpContext.RequestAborted`. Timeout token se prosleđuje kroz
Access adapter, `ITrustedAuditWriter`, `AuditWriter` i PostgreSQL store, koji ga
prosleđuje EF Core komandi. Timeout ili neuspešan zapis ne menja odluku niti izbor 401 ili 403.
Alarm `access.audit.lost` sadrži tip događaja, status i correlation ID.
To je zaseban log od dijagnostike grešaka pri evaluaciji ili određivanju subjekta. Kada je klijent prekinuo zahtev,
Audit operacija se i dalje može izvršavati do nezavisnog timeout-a.

Svaki obavezni `access.denied` događaj šalje se pojedinačno, bez agregacije
ili uzorkovanja. Kapacitet baze i održivu stopu upisa treba proveriti u
reprezentativnom okruženju zajedno sa vlasnicima Audit skladišta. Promene
u načinu evidentiranja obaveznih događaja zahtevaju dogovor sa vlasnicima
Audit ugovora.

Uspešne Access odluke se trenutno ne upisuju kao Access audit događaj: Audit
katalog prihvata `AccessDenied`, ali nema odgovarajući događaj za odluku
`Allow`. Do izmene vlasničkog ugovora `Platform.Audit`, dozvole se ne smeju
mapirati na događaj odbijanja.

`LoggerAccessAuditWriter` je lokalni fallback preko host `ILogger` ugovora. Centralni
`Platform.Audit` ugovor je integrisan za odbijanja kroz `CentralAccessAuditWriter`;
za uspešne odluke još nije definisan odgovarajući Audit event. Testovi koriste eksplicitne recording/throwing
audit fake-ove. `EmptyMembershipReader`
i `EmptyResourceDescriptorResolver` ostaju namerni fail-closed fallback-i za slučaj
da domenski adapteri nisu registrovani; ne predstavljaju placeholder poslovnu
logiku i ne mogu odobriti zahtev.

`AddAccessControl()` registruje katalog, policy registry i decision engine kao
singleton komponente. API host registruje `DecisionTraceAccessAuditWriter`
kao `IAccessAuditWriter` koji obavija `CentralAccessAuditWriter`. Dekorator
beleži privilegovani Allow u host loggeru. Engine trenutno poziva overload
bez traga odluke. Minimalni hostovi zadržavaju logger fallback. Politike i membership/resource readere
moraju biti singleton-safe. DI kreirani katalog/registar se zamrzavaju pre
prvog zahteva; moduli koriste isključivo `AddAccessAction`/`AddAccessPolicy`
pre `Build()`.
Audit loggers koriste host
logger kada je dostupan, a `NullLogger` fallback u minimalnim kontejnerima; modul
ne konfiguriše globalni logging hosta.

Za `assignment.read.own`, `attempt.read` i `attempt.submit` politika zahteva server-side potvrdu vlasništva.
Ako resolver vlasništva nije dostupan ili ne potvrdi vlasnika, pristup se odbija.
Ownership adapter je pripremljen kroz `IResourceOwnershipResolver`; konkretni domenski
moduli treba da ga obezbede kroz dogovorenu integraciju.

## Dijagram arhitekture

```mermaid
flowchart LR
  CLIENT["HTTP klijent"] -->|"GP-1"| HTTP["Rutiranje i provere hosta"]
  HTTP --> ACM["AccessControlMiddleware"]
  ACM --> SUBJECT["Server-side provider subjekta"]
  SUBJECT --> ACM
  ACM -->|"AccessRequest"| ENGINE["DefaultDenyAccessDecision"]
  CONFIG["Konfiguracija hosta"] -->|"GP-2"| REG["Katalog i registar"]
  REG --> ENGINE
  ENGINE --> POLICY["Registrovana politika"]
  POLICY <-->|"GP-3"| SOURCES["Server-side izvori konteksta"]
  POLICY --> ENGINE
  ENGINE -->|"AccessDecision"| ACM
  ACM -->|"Allow"| NEXT["Nastavak pipeline-a i handler"]
  ACM -->|"HTTP odbijanje, GP-5"| CLIENT
  ENGINE --> AUDIT["Access audit adapter"]
  ACM -->|"Rano odbijanje"| AUDIT
  AUDIT -->|"GP-4"| SINK["Centralni Audit ili host logger"]
```

Katalog i registar se zamrzavaju pri sastavljanju kompozicije. Startup provera
ponovo poziva zamrzavanje i validira pokrivenost politika. Dijagrami ispod
prikazuju redosled, podatke i kontrole na granicama GP-1 do GP-5.

## Dijagrami toka podataka

### 1. Konfiguracioni podaci

```mermaid
flowchart TB
  subgraph HOST["Host i moduli"]
    DEFS["AccessActions i dodatne ActionDefinition"]
    POLICIES["CourseRolePolicies i dodatne politike"]
    RULES["AddDefaultContextualRules / AddContextualRules"]
    OPTIONS["AccessConfigurationOptions i eksplicitni izuzeci"]
    ADAPTERS["Registrovani server-side adapteri"]
  end
  subgraph ACCESS["Platform.Access"]
    CATALOG["Validiran i zamrznut katalog"]
    REG["Zamrznut registar sa G6/G7 i opcionim G8"]
    LOADER["Snapshot loader i mapa resolvera po tipu"]
    CHECK["Startup freeze i validacija pokrivenosti politika"]
    READY["Kompozicija spremna"]
    ERROR["Greška pri pokretanju"]
  end
  DEFS -->|"GP-2 · definicije i validacija"| CATALOG
  POLICIES -->|"GP-2 · politike"| REG
  RULES -->|"GP-2 · skupovi pravila"| REG
  OPTIONS -->|"GP-2 · kriterijumi pokrivenosti"| CHECK
  ADAPTERS -->|"GP-2 · instalacija izvora"| LOADER
  LOADER --> REG
  CATALOG --> CHECK
  REG --> CHECK
  CHECK -->|"Validno"| READY
  CHECK -->|"Nevalidno"| ERROR
```

Identitet akcije, tip resursa, duplikati, registracija i lifetime politike
proveravaju se tokom kompozicije. Snapshot loader odbija duple resolvere za
isti tip. Startup validira pokrivenost politikama i izuzetke. Pokrivenost
obaveznim G8 pravilima i dostupnost domenskih podataka ostaju otvorene provere.
[Kompozicija](../../backend/Platform.Access/Composition/AccessServiceCollectionExtensions.cs) · [Startup provera](../../backend/Platform.Access/Composition/AccessConfigurationStartupCheck.cs)

### 2. HTTP zahtev i AccessRequest

```mermaid
flowchart TB
  CLIENT["HTTP klijent"] -->|"GP-1 · zahtev, ruta i mogući session cookie"| ROUTE["Rutiranje i ranije provere hosta"]
  ROUTE --> META["Access: provera endpoint metapodataka"]
  META -->|"Endpoint nije pronađen"| NEXT["Nastavak pipeline-a"]
  META -->|"Nedostaje / više zahteva ili legacy marker"| EARLY["Rano odbijanje i audit"]
  META -->|"Tačno jedan prihvatljiv RequireAccess"| SUBJECT["IAccessSubjectProvider"]
  SUBJECT --> ROLE["SystemRoleSubjectProvider"]
  ROLE --> DECOR["Dekoratori za odgovarajuće rute"]
  DECOR -->|"Sesijski izvori, uključujući keyed AuthoringSession"| SESSION["Validacija sesije / naloga"]
  DECOR -->|"Dalji unutrašnji provider"| BASE["ResolverAccessSubjectProvider i IRequestSubjectResolver"]
  SESSION --> RESULT["SubjectRef ili null"]
  BASE --> RESULT
  RESULT -->|"Obogaćivanje sistemskom ulogom iz direktorijuma"| ACTION["Validacija akcije i route ID-ja"]
  SUBJECT -->|"Greška providera"| EARLY
  ACTION -->|"Neispravni podaci"| EARLY
  ACTION -->|"Akcija, ResourceRef ili null, SubjectRef i TraceIdentifier"| REQUEST["AccessRequest"]
```

Spoljašnji `SystemRoleSubjectProvider` obogaćuje rezultat unutrašnjeg lanca.
Host registruje Identity, Revision i Authoring dekoratore, kao i dodatne
providere prema modulima i konfiguraciji. Authoring koristi keyed
`AuthoringSession`. Ostale grane koriste svoj sesijski izvor ili prosleđuju
zahtev unutrašnjem provideru. Baza lanca je `ResolverAccessSubjectProvider`
nad `IRequestSubjectResolver`. Klijentski route ID je selektor resursa.
Membership, vlasnik, stanje i vreme određuju se iz server-side izvora.
[Redosled u hostu](../../backend/Platform.Api/Program.cs) · [Authoring provider](../../backend/Platform.Api/Services/Identity/AuthoringAccessSubjectProvider.cs) · [Sistemska uloga](../../backend/Platform.Api/Security/IdentityAccess/SystemRoleSubjectProvider.cs) · [Izgradnja zahteva](../../backend/Platform.Access/AspNet/AccessControlMiddleware.cs)

### 3. Podaci odluke i politike

```mermaid
flowchart TB
  REQUEST["AccessRequest"] --> ENGINE["DefaultDenyAccessDecision"]
  ENGINE --> CHECK["Katalog, tip resursa, subjekt i politika"]
  CHECK -->|"UnknownAction, NoPolicy ili druga greška"| DENY["Deny"]
  CHECK -->|"Druga registrovana politika"| OTHER["IAccessPolicy ili IOutcomeAccessPolicy"]
  CHECK -->|"Ugrađena kursna politika"| ROLE["G6 · CourseRoleAccessPolicy"]
  ROLE <-->|"GP-3 · kurs, vlasnik po potrebi i prvo čitanje članstva"| LEGACY["Descriptor resolver i membership reader"]
  ROLE -->|"Odbijanje"| DENY
  ROLE -->|"Permit"| LOAD["EvaluationSnapshotLoader"]
  LOAD <-->|"GP-3 · opis, status i atributi resursa"| RESOURCE["IResourceAttributeResolver"]
  LOAD <-->|"GP-3 · grantovi po nosiocu i akciji"| GRANTS["IElevatedGrantReader"]
  LOAD <-->|"GP-3 · drugo čitanje članstva za utvrđeni kurs"| MEMBER["IMembershipReader"]
  CLOCK["TimeProvider hosta"] -->|"Serversko UTC vreme"| LOAD
  LOAD --> GUARD["G7 · OwnershipScopeGuard"]
  GUARD -->|"Deny / nedostaje podatak"| DENY
  GUARD -->|"Permit i registrovana pravila"| RULESET["G8 · zahtevi i zabrane"]
  GUARD -->|"Permit i skup pravila nije registrovan"| OUTCOME["PolicyResult"]
  RULESET --> OUTCOME
  OTHER -->|"Bool ili PolicyResult"| MAP["Mapiranje ishoda u AccessDecision"]
  OUTCOME --> MAP
  MAP -->|"true ili Permit bez razloga odbijanja"| ALLOW["Allow"]
  MAP -->|"false, Deny, Indeterminate ili nevažeći ishod"| DENY
  ENGINE -->|"Kvar evaluacije, timeout ili otkazivanje"| DENY
```

Provera uloge prethodi snapshotu. Resolver opisa i čitač grantova pokreću se
paralelno. Drugo čitanje članstva sledi po dobijanju kursa iz opisa. Descriptor
resolver u G6 mora podržati i `IResourceOwnershipResolver` kada je potrebno
vlasništvo. Snapshot proverava tip i ID opisa i vezu članstva sa nalogom i
kursom. Politika `results.sensitive.read` koristi grantove u izolaciji.
Trenutna API kompozicija drži tu akciju u `ActionsWithoutPolicy`.
[Kompozicija politike](../../backend/Platform.Access/Infrastructure/Policies/ContextualAccessPolicy.cs) · [Snapshot loader](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs) · [Engine](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs)

### 4. Audit podaci

```mermaid
flowchart TB
  ENGINE["Decision engine"] -->|"AccessRequest + AccessDecision, bez trace-a"| WRITER["IAccessAuditWriter"]
  EARLY["Rano middleware odbijanje"] -->|"AccessRequest + Deny"| WRITER
  WRITER -->|"API host"| DECOR["DecisionTraceAccessAuditWriter"]
  WRITER -->|"Minimalni host"| FALLBACK["LoggerAccessAuditWriter"]
  DECOR -->|"Privilegovani Allow, trace=none"| LOG["Host logger"]
  DECOR -->|"Prosleđuje svaki ishod"| CENTRAL["CentralAccessAuditWriter"]
  CENTRAL -->|"Deny"| MAPPER["AccessDeniedAuditMapper"]
  CENTRAL -->|"Allow"| DONE["Bez centralnog Access događaja"]
  MAPPER -->|"GP-4 · validirani detalji i kontekst aktera"| TRUSTED["ITrustedAuditWriter"]
  TRUSTED --> STORE["Audit skladište"]
  TRUSTED -->|"Zapis nedostupan ili odbijen"| ALARM["access.audit.lost"]
  WRITER -->|"Izuzetak ili timeout upisa, odluka ostaje ista"| ALARM
  FALLBACK -->|"Deny"| LOG
  ALARM --> LOG
```

Dekorator ima overload za trag odluke. Engine ga trenutno ne poziva.
Privilegovani `Allow` ima strukturisani dijagnostički log. Centralni Audit
skladišti `access.denied` kada je upis uspešan. Audit ima nezavisan timeout.
Nestanak zapisa i kašnjenje baze ostaju operativni rizici.
[Registracija adaptera](../../backend/Platform.Api/Security/AccessAudit/AccessAuditRegistration.cs) · [Trace dekorator](../../backend/Platform.Access/Infrastructure/Auditing/DecisionTraceAccessAuditWriter.cs) · [Centralni upis](../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs)

### 5. Rezultat HTTP obrade

```mermaid
flowchart TB
  ROUTE["Rutiranje i korelacija"] --> PRE["CSRF i ranije provere za odgovarajuće rute"]
  PRE -->|"Nastavak"| ACM["AccessControlMiddleware"]
  PRE -->|"Raniji odgovor hosta"| CLIENT["HTTP klijent"]
  ACM -->|"Allow ili nema odabranog endpoint-a"| NEXT["Nastavak pipeline-a"]
  NEXT --> SESSION["Dodatna provera sesije gde je uključena"]
  SESSION -->|"Nastavak"| ENDPOINT["Endpoint ili dalji pipeline"]
  SESSION -->|"Sesija nedostaje ili ne važi"| S401["401 iz session middleware-a"]
  ACM -->|"Neispravna metadata ili greška subject providera"| F403["403 ProblemDetails"]
  ACM -->|"Ostalo odbijanje / greška"| STATUS["Provera odsutnog subjekta ili Unauthenticated"]
  STATUS -->|"Neautentifikovan"| U401["401 ProblemDetails"]
  STATUS -->|"Drugo odbijanje"| F403
  U401 -->|"GP-5 · javni odgovor"| CLIENT
  F403 -->|"GP-5 · javni odgovor"| CLIENT
  S401 --> CLIENT
  ENDPOINT --> CLIENT
```

Access `ProblemDetails` sadrži generički status, `correlationId` i
`Cache-Control: no-store`. Handler se ne izvršava nakon Access odbijanja.
Host ima posebne rute sa proverom sesije pre Access-a i dodatnu proveru tamo
gde je registrovana posle Access-a. Odgovori tih provera pripadaju hostu.
[API pipeline](../../backend/Platform.Api/Program.cs) · [Access odgovor](../../backend/Platform.Access/AspNet/AccessProblemDetailsWriter.cs)

### Granice poverenja

| Granica | Podaci koji prelaze granicu | Kontrola i preostali uslov |
|---|---|---|
| GP-1 · HTTP klijent → API | Sesijski cookie i route vrednosti | Host validira sesiju. Tip resursa i akcija dolaze iz endpoint metapodataka. Access normalizuje ID. Autoritativni subjekt potiče iz server-side providera. |
| GP-2 · Kompozicija hosta → Access | Definicije, politike, pravila, izuzeci i DI izvori | Validacija, zamrzavanje i jedan singleton za politiku. Host mora obezbediti potrebne G8 skupove i odgovarajuće izvore. |
| GP-3 · Vlasnici podataka → politika | Status, atributi, članstvo, delegacije, kurs, vlasnik, grantovi i serversko vreme | Vezivanje opisa za traženi tip i ID, članstva za subjekt i kurs, grantova za akciju i nosioca. Autoritativnost, svežina i usklađenost više čitanja zavise od adaptera. |
| GP-4 · Access/API → Audit i logger | Ishod, validirani detalji politike i korelacija, identitet aktera gde je predviđen | Audit mapiranje i filtriranje, nezavisan timeout i alarm pri gubitku. Dostupnost, trajnost i kapacitet zavise od hosta i Audit skladišta. |
| GP-5 · Access → HTTP klijent | Status, generički odgovor i korelacija | Interni razlog i trag ostaju izvan Access HTTP odgovora. Direktna provera ekvivalentnosti odgovora za tuđi i nepostojeći resurs još nedostaje. |

## Bezbednosna analiza i negativni testovi

Ovo poglavlje opisuje bezbednosne kontrole modula i testove koji ih proveravaju.
**Nema odgovarajućeg testa** označava da za opisani scenario nema direktne
provere na navedenom nivou. Jedinični testovi proveravaju ponašanje pojedinačnih
komponenti. Za registraciju politika, izbor izvora podataka i ponašanje kroz
HTTP potrebni su integracioni testovi sa odgovarajućom kompozicijom hosta.

### ACC-05 — podrazumevano odbijanje i HTTP granica

| Garancija ili scenario provere | Implementacija | Negativni test u Platform.Access.Tests |
|---|---|---|
| Nepoznata, prazna ili nevažeća akcija daje `UnknownAction`. Provera koristi tačan ID iz kataloga. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs), [`ActionId`](../../backend/Platform.Access/Domain/ValueObjects/ActionId.cs) | [`ACC05_InvalidOrUnknownAction_DeniedAsUnknownAction`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L77), [`ACC05_NullAction_DeniedAsUnknownAction`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L89), [`ACC05_RandomActionStrings_NeverAllowedUnlessExactlyRegistered`](../../backend/Platform.Access.Tests/ActionIdFuzzTests.cs#L38) |
| Poznata akcija bez politike daje `NoPolicy` za sve testirane tipove subjekta, uključujući javnu akciju. Isto važi kad registar prijavi politiku, a vrati null. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | [`ACC05_NoActionInCatalogWithoutPolicyIsEverAllowed_AllSubjectStates`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L169), [`ACC05_PublicActionWithoutPolicy_StillDenied`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L259), [`ACC05_RegistryReportsFoundButReturnsNull_DeniedAsNoPolicy`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L196) |
| Samo eksplicitni permit daje pristup. Odbijanje politike, neodređen, null, nepoznat ili kontradiktoran rezultat daju Deny. Politika ne može da predstavi svoj razlog kao razlog rezervisan za engine. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | [`ACC05_PolicyRefuses_Denied`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L286), [`ACC08_Outcome_Exhaustive_AllowOnlyForPermitWithoutReason_AndDenyNeverCarriesEngineReasons`](../../backend/Platform.Access.Tests/OutcomePolicyEngineTests.cs#L144), [`ACC08_Outcome_NullResult_DeniedAsPolicyError`](../../backend/Platform.Access.Tests/OutcomePolicyEngineTests.cs#L133) |
| Anonimni subjekt i neaktivan nalog na zaštićenoj akciji se odbijaju pre politike. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | [`ACC08_Outcome_AnonymousOnProtectedAction_PolicyIsNeverCalled`](../../backend/Platform.Access.Tests/OutcomePolicyEngineTests.cs#L255), [`ACC08_Outcome_NonActiveAccount_PolicyIsNeverCalled`](../../backend/Platform.Access.Tests/OutcomePolicyEngineTests.cs#L244) |
| Neusklađen scope ili tip resursa i neispravan identitet politike sprečavaju dozvolu. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | [`ACC05_CourseActionWithoutResource_DeniedAsPolicyError`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L112), [`ACC05_NonCourseActionWithResource_DeniedAsPolicyError`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L122), [`ACC05_UndefinedActionScope_DeniedAsPolicyError`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L132), [`ACC08_Outcome_BlankPolicyIdOrVersion_DeniedAndNotCalled`](../../backend/Platform.Access.Tests/OutcomePolicyEngineTests.cs#L268), [`ACC05_Composition_AuditActionWithoutPolicyOrCorrectResource_IsDenied`](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L471) |
| Greška kataloga, registra ili politike, otkazivanje i istek evaluacije daju Deny, uključujući asinhroni kvar i politiku koja ignoriše token. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | [`ACC05_CatalogThrows_DeniedAsPolicyError`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L409), [`ACC05_RegistryThrows_DeniedAsPolicyError`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L420), [`ACC05_PolicyFaultsAsynchronously_DeniedAsPolicyError`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L337), [`ACC05_CallerCancellation_DeniedNotThrown`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L359), [`ACC05_PolicyIgnoringCancellation_StillReturnsDenyWithinTimeout`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L396) |
| Nevažeće ili duple deklaracije se odbijaju. Strogi režim odbija nedostajuću politiku bez izuzetka i izuzetak koji ima politiku. | [`ActionCatalogValidator`](../../backend/Platform.Access/Infrastructure/Catalog/ActionCatalogValidator.cs), [`AccessConfigurationValidator`](../../backend/Platform.Access/Application/Services/AccessConfigurationValidator.cs), [`AccessServiceCollectionExtensions`](../../backend/Platform.Access/Composition/AccessServiceCollectionExtensions.cs) | [`ACC05_Composition_RejectsDuplicateActionAndPolicyRegistrations`](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L134), [`ACC05_Catalog_RejectsInvalidResourceTypeUsingMetadataRules`](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L259), [`ACC05_Catalog_RejectsUnknownScope`](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L249), [`ACC05_Startup_StrictCoverageWithMissingPolicies_PreventsStart`](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L425), [`ACC05_Validator_ExemptActionThatAlsoHasPolicy_Rejected`](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L343), [`ACC05_Validator_ExemptionForUnknownAction_Rejected`](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L333), [`ACC05_Startup_PolicyForUnknownAction_PreventsStart`](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L416) |
| Katalog i registar se zamrzavaju. Uz uključene host DI provere, singleton politika sa scoped zavisnošću sprečava start. | [`AccessConfigurationStartupCheck`](../../backend/Platform.Access/Composition/AccessConfigurationStartupCheck.cs), [`AccessServiceCollectionExtensions`](../../backend/Platform.Access/Composition/AccessServiceCollectionExtensions.cs), [`Program`](../../backend/Platform.Api/Program.cs) | [`ACC05_Startup_FreezesActionAndPolicyRegistration`](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L399), [`ACC05_Composition_ScopeValidationRejectsScopedPolicyDependency`](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L164) |
| Ruta bez zahteva za pristup ili sa više zahteva se odbija. Grupni zahtev se primenjuje i stvarne API rute podležu proveri metadata. | [`AccessControlMiddleware`](../../backend/Platform.Access/AspNet/AccessControlMiddleware.cs) | [`ACC05_Route_without_metadata_is_fallback_denied`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L254), [`ACC05_Multiple_requirements_are_denied_and_audited`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L322), [`ACC05_Group_level_RequireAccess_is_enforced`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L202), [`ACC05_Every_real_route_has_exactly_one_access_requirement`](../../backend/Platform.Access.Tests/ApiEndpointCoverageTests.cs#L16) |
| Legacy javni ili delegirani marker izaziva odbijanje čak i uz prisutan `RequireAccess`. | [`AccessControlMiddleware`](../../backend/Platform.Access/AspNet/AccessControlMiddleware.cs) | **Nema odgovarajućeg testa** |
| Nevažeći ili predugačak ID iz route se odbija pre engine-a. Tip resursa je deklarisan u endpoint metadata. | [`AccessControlMiddleware`](../../backend/Platform.Access/AspNet/AccessControlMiddleware.cs), [`AccessMetadataRules`](../../backend/Platform.Access/AspNet/AccessMetadataRules.cs) | [`ACC05_Invalid_resource_id_is_denied_before_engine`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L356), [`ACC05_Overlong_resource_id_is_denied_before_engine`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L366), [`ACC05_RequireAccess_rejects_invalid_registrations`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L447) |
| Kvar subject providera ili engine-a i null ili nepoznat ishod ne propuštaju zahtev do handlera. | [`AccessControlMiddleware`](../../backend/Platform.Access/AspNet/AccessControlMiddleware.cs) | [`ACC05_Subject_provider_failure_is_denied`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L402), [`ACC05_Engine_exception_is_denied`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L384), [`ACC05_Engine_timeout_is_denied_not_propagated`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L393), [`ACC05_Null_decision_is_denied`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L335), [`ACC05_Unknown_outcome_value_is_denied`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L344) |
| HTTP odbijanje ne pokreće handler. Anonimno odbijanje dobija 401. Proveren 403 je generički i ima `no-store`. | [`AccessControlMiddleware`](../../backend/Platform.Access/AspNet/AccessControlMiddleware.cs), [`AccessProblemDetailsWriter`](../../backend/Platform.Access/AspNet/AccessProblemDetailsWriter.cs) | [`ACC05_Deny_does_not_call_handler_and_returns_generic_403`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L211), [`ACC05_Anonymous_subject_gets_401`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L237) |
| Ekvivalentan javni odgovor za postojeći tuđi i nepostojeći resurs, uz izuzimanje dinamičkog correlation ID-ja. | [`AccessProblemDetailsWriter`](../../backend/Platform.Access/AspNet/AccessProblemDetailsWriter.cs) | **Nema odgovarajućeg testa** |

### ACC-08 — poreklo konteksta, vlasništvo i pravila

| Garancija ili scenario provere | Implementacija | Negativni test u Platform.Access.Tests |
|---|---|---|
| Identitet dolazi od server-side subject providera. Klijentski headeri i query parametri u testiranom zahtevu ne menjaju subjekt ili korelaciju. Sistemska uloga dolazi sa servera i greška direktorijuma ne daje admin ulogu. | [`AccessControlMiddleware`](../../backend/Platform.Access/AspNet/AccessControlMiddleware.cs), [`SystemRoleSubjectProvider`](../../backend/Platform.Api/Security/IdentityAccess/SystemRoleSubjectProvider.cs) | [`ACC05_Client_supplied_identity_role_course_and_correlation_are_ignored`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L421), [`ACC08_RequestHeaderRole_IsIgnoredAndStatePreserved`](../../backend/Platform.Access.Tests/SystemRoleSubjectProviderTests.cs#L43), [`ACC08_AdminDirectoryException_FailsClosedAndLogsOnlyExceptionType`](../../backend/Platform.Access.Tests/SystemRoleSubjectProviderTests.cs#L70), [`ACC08_InvalidSubjectId_AdminRoleRemainsNone`](../../backend/Platform.Access.Tests/SystemRoleSubjectProviderTests.cs#L32) |
| Kombinovana HTTP provera lažnih atributa vlasništva, kursa, statusa i vremena kroz telo zahteva i stvarnu kontekstualnu politiku. | [`AccessControlMiddleware`](../../backend/Platform.Access/AspNet/AccessControlMiddleware.cs), [`EvaluationSnapshotLoader`](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs) | **Nema odgovarajućeg testa** |
| Razvojni izvori se aktiviraju samo u Development uz eksplicitni flag. Podrazumevani izvori nemaju članstvo ili opis resursa koji bi dali pristup. | [`AccessDevelopmentServiceCollectionExtensions`](../../backend/Platform.Access/Composition/AccessDevelopmentServiceCollectionExtensions.cs), [`AccessServiceCollectionExtensions`](../../backend/Platform.Access/Composition/AccessServiceCollectionExtensions.cs) | [`ACC08_FlagOutsideDevelopment_RegistersNothing`](../../backend/Platform.Access.Tests/DevelopmentSourcesTests.cs#L26), [`ACC08_DevelopmentWithoutExplicitTrue_RegistersNothing`](../../backend/Platform.Access.Tests/DevelopmentSourcesTests.cs#L39), [`ACC08_ProductionHost_UsesEmptySourcesEvenWithFlag`](../../backend/Platform.Access.Tests/DevelopmentSourcesTests.cs#L84), [`AddAccessControl_DefaultContextReaders_DenyCourseActions`](../../backend/Platform.Access.Tests/CourseRoleAccessPolicyTests.cs#L218) |
| Uloga se vezuje za aktivno članstvo konkretnog korisnika i kurs konkretnog resursa. Tuđe ili ukinuto članstvo ne daje dozvolu. | [`CourseRoleAccessPolicy`](../../backend/Platform.Access/Infrastructure/Policies/CourseRoleAccessPolicy.cs), [`OwnershipScopeGuard`](../../backend/Platform.Access/Infrastructure/Guards/OwnershipScopeGuard.cs) | [`NonActiveMembership_IsDenied`](../../backend/Platform.Access.Tests/CourseRoleAccessPolicyTests.cs#L122), [`MissingMembership_IsDenied`](../../backend/Platform.Access.Tests/CourseRoleAccessPolicyTests.cs#L114), [`ACC08_MembershipAccountDifferentFromSubject_Denies`](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L162), [`ACC08_RoleFromDifferentCourse_DeniesContextMismatch`](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L171), [`ACC08_GuardPipeline_MembershipRevokedBetweenDecisions_DenyNext`](../../backend/Platform.Access.Tests/Snapshots/GuardPipelineTests.cs#L98) |
| Vlasništvo i dozvoljena relacija se proveravaju tamo gde ih akcija zahteva. Student ne dobija pristup tuđem pokušaju ni unutar istog kursa. Vlasništvo samo ne zamenjuje ulogu. | [`OwnershipScopeGuard`](../../backend/Platform.Access/Infrastructure/Guards/OwnershipScopeGuard.cs), [`CourseRoleAccessPolicy`](../../backend/Platform.Access/Infrastructure/Policies/CourseRoleAccessPolicy.cs) | [`ACC08_CourseRoleWithoutOwner_DoesNotPermitOwnershipAction`](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L133), [`ACC08_OwnerWithoutCourseRole_DoesNotPermit`](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L125), [`ACC08_StudentReadsAttemptOfClassmateInSameCourse_Deny`](../../backend/Platform.Access.Tests/DevelopmentSourcesTests.cs#L237), [`ACC08_StudentSubmitsAttemptOfClassmateInSameCourse_Deny`](../../backend/Platform.Access.Tests/DevelopmentSourcesTests.cs#L249), [`ACC08_ActionRelationMatrix_MatchesPolicyDefinition`](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L25) |
| Asistent mora imati eksplicitnu delegaciju za konkretnu delegabilnu akciju. | [`CourseRoleAccessPolicy`](../../backend/Platform.Access/Infrastructure/Policies/CourseRoleAccessPolicy.cs), [`OwnershipScopeGuard`](../../backend/Platform.Access/Infrastructure/Guards/OwnershipScopeGuard.cs) | [`Assistant_IsDeniedWhenActionWasNotDelegated`](../../backend/Platform.Access.Tests/CourseRoleAccessPolicyTests.cs#L66), [`ACC08_AssistantDelegationForNonDelegableLabDraftManage_Denies`](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L115) |
| Opis drugog resursa i članstvo drugog korisnika ili kursa se odbacuju. Grantovi za drugog nosioca ili akciju se filtriraju. | [`EvaluationSnapshotLoader`](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs) | [`ACC08_Load_DescriptorForDifferentResource_Rejected`](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L355), [`ACC08_Load_MembershipOfAnotherAccountOrCourse_Rejected`](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L364), [`ACC08_Load_GrantsOfOtherHoldersOrActions_AreDropped`](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L378) |
| Atributi i grantovi kopiraju se u snapshot. Nova odluka čita ažurirane podatke i serversko vreme. | [`EvaluationSnapshotLoader`](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs), [`ContextualAccessPolicy`](../../backend/Platform.Access/Infrastructure/Policies/ContextualAccessPolicy.cs) | [`ACC08_Load_AttributesAreCopied_LaterSourceChangeDoesNotAffectSnapshot`](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L406), [`ACC08_Load_SnapshotGrantListCannotBeChangedThroughTheSourceList`](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L435), [`ACC08_Pipeline_SourceChangedBetweenDecisions_NextDecisionSeesIt`](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L155), [`ACC08_Pipeline_ClockMovesBetweenDecisions_NextDecisionSeesIt`](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L142) |
| Nedostajući resurs ili atribut, atribut pogrešnog tipa i nepoznata vrednost u zabrani ne daju permit. Greška ili timeout resolvera završava odbijanjem u engine-u. | [`ContextualAccessPolicy`](../../backend/Platform.Access/Infrastructure/Policies/ContextualAccessPolicy.cs), [`RuleSet`](../../backend/Platform.Access/Application/Rules/RuleSet.cs), [`SnapshotConditions`](../../backend/Platform.Access/Application/Rules/SnapshotConditions.cs) | [`ACC08_Pipeline_ResourceNotFound_DeniedAsMissingAttribute`](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L171), [`ACC08_Pipeline_MissingProhibitionAttribute_NeverAllowed`](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L194), [`ACC08_AttrEquals_WrongTypeInSource_IsUnknownNotFalse`](../../backend/Platform.Access.Tests/Rules/SnapshotConditionTests.cs#L66), [`ACC08_Pipeline_ResolverIgnoringCancellation_DeniedWithinPolicyTimeout`](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L233), [`ACC08_Pipeline_ResolverFaultsAsynchronously_DeniedAsPolicyError`](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L219) |
| Zabrana nadjačava ispunjene uslove. Redosled pravila ne menja ishod, a dodavanje pravila ne pretvara odbijanje u permit. | [`RuleSet`](../../backend/Platform.Access/Application/Rules/RuleSet.cs), [`RuleEvaluation`](../../backend/Platform.Access/Application/Rules/RuleEvaluation.cs) | [`ACC08_ProhibitionTrue_OverridesAllRequirements`](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L28), [`ACC08_RuleOrder_NeverChangesVerdictReasonOrRuleId`](../../backend/Platform.Access.Tests/Rules/RulePropertyTests.cs#L46), [`ACC08_AddingAnyRule_NeverTurnsNonPermitIntoPermit`](../../backend/Platform.Access.Tests/Rules/RulePropertyTests.cs#L65) |
| Prazan skup obaveznih pravila, dupli ID-jevi ili preveliko stablo pravila se odbijaju. Skup pravila se kopira. | [`RuleSet`](../../backend/Platform.Access/Application/Rules/RuleSet.cs), [`RuleLimits`](../../backend/Platform.Access/Application/Rules/RuleLimits.cs) | [`ACC08_NoRequirements_Rejected_BecauseItWouldPermitEverything`](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L120), [`ACC08_DuplicateRuleIds_RejectedAcrossRequirementsAndProhibitions`](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L128), [`ACC08_DepthAtLimit_AcceptedAndOneOver_Rejected`](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L184), [`ACC08_NodeCountAtLimit_AcceptedAndOneOver_Rejected`](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L198), [`ACC08_TooManyRules_Rejected`](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L226), [`ACC08_CallerCannotMutateRulesAfterConstruction`](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L259) |
| Serversko vreme na samom roku i posle njega odbija zahtev koji traži `NowBefore`. Dostizanje limita pokušaja i arhivirani kurs odbijaju se u testovima pravila. | [`SnapshotConditions`](../../backend/Platform.Access/Application/Rules/SnapshotConditions.cs), [`RuleSet`](../../backend/Platform.Access/Application/Rules/RuleSet.cs) | [`ACC08_Pipeline_DeadlineBoundary_UsesServerClock`](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L128), [`ACC08_LessThan_BetweenAttributes_StrictAndFailClosed`](../../backend/Platform.Access.Tests/Rules/SnapshotConditionTests.cs#L211), [`ACC08_ComposedRules_ArchivedCourse_ProhibitionDenies`](../../backend/Platform.Access.Tests/Rules/SnapshotConditionTests.cs#L274) |
| Potrebno je kroz registrovanu kompoziciju dokazati da `attempt.create` odbija neaktivnu dodelu, dostignut limit, istekao rok i arhivirani kurs ili laboratoriju. | [`ContextualAccessRules`](../../backend/Platform.Access/Domain/Constants/ContextualAccessRules.cs), [`Program`](../../backend/Platform.Api/Program.cs) | **Nema odgovarajućeg testa** |
| Potrebno je kroz registrovanu kompoziciju proveriti pogrešan ili nedostajući status za `attempt.submit`, `attempt.read.course` i `attempt.review`. Generički test `StatusIn` i provera imena pravila daju parcijalni dokaz. | [`ContextualAccessRules`](../../backend/Platform.Access/Domain/Constants/ContextualAccessRules.cs), [`ContextualAccessPolicy`](../../backend/Platform.Access/Infrastructure/Policies/ContextualAccessPolicy.cs) | **Nema odgovarajućeg testa** |
| Atributi koji bi zadovoljili sva pravila ne mogu da prebace odluku preko odbijanja vlasništva. Matrica i guard pipeline dokazuju odbijanje u guard-u, a poseban test punog toka sa takvim atributima nedostaje. | [`ContextualAccessPolicy`](../../backend/Platform.Access/Infrastructure/Policies/ContextualAccessPolicy.cs), [`OwnershipScopeGuard`](../../backend/Platform.Access/Infrastructure/Guards/OwnershipScopeGuard.cs) | **Nema odgovarajućeg testa** |

### Privilegovani pristup i audit

| Garancija ili scenario provere | Implementacija | Negativni test u Platform.Access.Tests |
|---|---|---|
| U izolovanoj politici za `results.sensitive.read` neophodni su admin uloga i važeći grant za odgovarajućeg nosioca, akciju i scope. Opozvan, istekao, budući ili samostalno izdat grant se odbija. | [`ResultsSensitiveReadPolicy`](../../backend/Platform.Access/Infrastructure/Grants/ResultsSensitiveReadPolicy.cs), [`ElevatedGrantValidator`](../../backend/Platform.Access/Infrastructure/Grants/ElevatedGrantValidator.cs) | [`Engine_DeniesAdministratorWithoutGrant`](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L219), [`NonAdministratorWithValidGrant_IsDenied`](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L111), [`AdministratorWithGrantForAnotherCourse_IsDenied`](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L93), [`GrantForAnotherAction_IsRejected`](../../backend/Platform.Access.Tests/Grants/ElevatedGrantValidatorTests.cs#L86), [`GrantForAnotherResource_IsRejected`](../../backend/Platform.Access.Tests/Grants/ElevatedGrantValidatorTests.cs#L94), [`RevokedGrant_IsRejected`](../../backend/Platform.Access.Tests/Grants/ElevatedGrantValidatorTests.cs#L78), [`ExpiredGrant_IsRejectedExactlyAtExpiry`](../../backend/Platform.Access.Tests/Grants/ElevatedGrantValidatorTests.cs#L60), [`GrantNotYetActive_IsRejectedUntilNotBefore`](../../backend/Platform.Access.Tests/Grants/ElevatedGrantValidatorTests.cs#L69), [`SelfIssuedGrant_IsRejected`](../../backend/Platform.Access.Tests/Grants/ElevatedGrantValidatorTests.cs#L119) |
| API trenutno drži `results.sensitive.read` u `ActionsWithoutPolicy`. Dokaz iz izolovane politike ne potvrđuje aktivaciju u API hostu. Opšti test dokazuje da akcija bez politike daje Deny, a dedikovana provera trenutne API konfiguracije nedostaje. | [`Program`](../../backend/Platform.Api/Program.cs), [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | **Nema odgovarajućeg testa** |
| Nedostupnost audita, timeout ili prekid HTTP zahteva ne pretvaraju Deny u Allow. Upis ima nezavisan token i vremensko ograničenje. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs), [`AccessControlMiddleware`](../../backend/Platform.Access/AspNet/AccessControlMiddleware.cs), [`CentralAccessAuditWriter`](../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs) | [`ACC05_AuditThrows_DenyStaysDeny`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L467), [`ACC05_AuditTimeoutCancelsWriterOperationAndPreservesDenial`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L491), [`ACC05_RequestAbortedDoesNotCancelAuditBeforeIndependentTimeout`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L280), [`PlatformApi_UnavailableAuditStillReturns403AndLogsAlarm`](../../backend/Platform.Access.Tests/Auditing/AccessAuditHostIntegrationTests.cs#L172) |
| Nevažeći ID poznatog aktera ne mapira se na anonimnog. Nevažeći opcioni detalji se izostavljaju. Korelacija dolazi iz odluke, a centralni alarm ne beleži podatke o akteru ili detalje greške. | [`AccessDeniedAuditMapper`](../../backend/Platform.Api/Security/AccessAudit/AccessDeniedAuditMapper.cs), [`CentralAccessAuditWriter`](../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs) | [`SubjectWithInvalidUserGuid_IsNotMappedToAnonymous`](../../backend/Platform.Access.Tests/Auditing/AccessDeniedAuditMapperTests.cs#L135), [`InvalidOptionalDetails_AreOmittedSoTheDenialIsStillRecorded`](../../backend/Platform.Access.Tests/Auditing/AccessDeniedAuditMapperTests.cs#L49), [`PlatformApi_AuditOmitsCrLfAndLogsOnlySafeFailureFields`](../../backend/Platform.Access.Tests/Auditing/AccessAuditHostIntegrationTests.cs#L103), [`ACC05_CorrelationId_IsSanitizedAndBoundedBeforeReturningDecision`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L142) |
| Dijagnostički trace izostavlja nevažeće identifikatore i ograničen je na 16 koraka. Vrednosti atributa i trace odluke ne izlaze kroz javni model. | [`DecisionTraceFormatter`](../../backend/Platform.Access/Infrastructure/Auditing/DecisionTraceFormatter.cs), [`DecisionTraceAccessAuditWriter`](../../backend/Platform.Access/Infrastructure/Auditing/DecisionTraceAccessAuditWriter.cs), [`AccessDecision`](../../backend/Platform.Access/Domain/Models/AccessDecision.cs) | [`UntrustedIdentifier_IsNeverWritten`](../../backend/Platform.Access.Tests/Auditing/DecisionTraceFormatterTests.cs#L51), [`LongTrace_IsCutAtSixteenStepsAndMarkedTruncated`](../../backend/Platform.Access.Tests/Auditing/DecisionTraceFormatterTests.cs#L71), [`UntrustedValues_AreNeverWrittenToTheLog`](../../backend/Platform.Access.Tests/Auditing/DecisionTraceAccessAuditWriterTests.cs#L146), [`ACC08_Trace_ContainsOnlyIdAndResult_NoAttributeValuesLeak`](../../backend/Platform.Access.Tests/Rules/RuleEvaluationMappingTests.cs#L101), [`ACC08_Outcome_AccessDecisionHasNoTraceField`](../../backend/Platform.Access.Tests/OutcomePolicyEngineTests.cs#L310) |
| Centralni audit upisuje odbijanja. Privilegovani Allow ima dijagnostički log, dok centralni Audit ugovor nema događaj za Allow. | [`CentralAccessAuditWriter`](../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs), [`DecisionTraceAccessAuditWriter`](../../backend/Platform.Access/Infrastructure/Auditing/DecisionTraceAccessAuditWriter.cs) | [`Allow_IsNotWritten`](../../backend/Platform.Access.Tests/Auditing/CentralAccessAuditWriterTests.cs#L114), [`NonPrivilegedAllow_IsNotLogged`](../../backend/Platform.Access.Tests/Auditing/DecisionTraceAccessAuditWriterTests.cs#L126), [`AllowForActionOutsideTheCatalog_IsNotLoggedAsPrivileged`](../../backend/Platform.Access.Tests/Auditing/DecisionTraceAccessAuditWriterTests.cs#L136) |
| Pojedinačni centralni upis svakog obaveznog odbijanja i održivost pod opterećenjem. Postoje testovi pojedinačnog upisa i ponašanja pri kvaru, a provera serije pod opterećenjem nedostaje. | [`CentralAccessAuditWriter`](../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs), [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | **Nema odgovarajućeg testa** |

### Granice garancija i otvorena pokrivenost

- **Registracija kontekstualnih pravila.** API poziva `AddDefaultContextualRules()` pre `AddAccessControl()`. Kada provere uloge i vlasništva daju Permit, politika bez registrovanog skupa pravila vraća taj ishod. Primena roka, limita i statusa zato zavisi od registracije u hostu. **Nema odgovarajućeg testa** koji simulira izostavljenu registraciju za akciju kojoj su ta pravila potrebna. [Kompozicija](../../backend/Platform.Access/Composition/AccessServiceCollectionExtensions.cs) · [Kontekstualna politika](../../backend/Platform.Access/Infrastructure/Policies/ContextualAccessPolicy.cs)
- **Status laboratorije.** Kontekstualna pravila postoje za četiri akcije navedene u tabeli. Provera pristupa nacrtu kroz `lab.read` nije definisana u tom skupu. **Nema odgovarajućeg testa** za to kontekstualno ograničenje. [Katalog pravila](../../backend/Platform.Access/Domain/Constants/ContextualAccessRules.cs)
- **Granica između modula.** Access veruje registrovanim server-side izvorima i eksplicitnim politikama drugih modula. Tačnost izvora, izdavanje grantova i ponovna provera pri promeni podataka između odluke i izvršenja pripadaju vlasnicima operacija. Snapshot kopira mapu atributa i listu grantova. Skup delegacija ostaje deo objekta koji vrati čitač članstva. **Nema odgovarajućeg testa** za atomarnost operacije i autorizacije ili čuvanje istorijskih rezultata nakon promene vlasništva. [Učitavanje snapshot-a](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs)
- **Servisni identitet.** API trenutno navodi `evaluation.task.process` među akcijama bez politike. Opšte odbijanje akcija bez politike je pokriveno. **Nema odgovarajućeg testa** za matricu akcija konkretnog servisnog identiteta. [API kompozicija](../../backend/Platform.Api/Program.cs)
- **Audit i operativna ograničenja.** Testovi proveravaju sanitizaciju pojedinačnih polja, vremensko ograničenje i očuvanje odluke pri kvaru. **Nema odgovarajućeg testa** za skeniranje Git istorije i produkcionih zapisa na tajne, kapacitet trajnog upisa ili propagaciju timeout-a do stvarne PostgreSQL komande. Timeout ograničava čekanje. Izvršavanje u adapteru koji ignoriše token može da se nastavi. [Engine](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs)

### Model pretnji

Tabela povezuje svaku pretnju sa kontrolom, testom i njegovim ograničenjem.
Detaljne tabele iznad navode dodatne negativne slučajeve i asercije.

| ID | Rizik i kontrola | Dokaz i ograničenje |
|---|---|---|
| T1 | Akcija bez politike se odbija | [`ACC05_KnownActionWithoutPolicy_DeniedAsNoPolicy`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L157) proverava razlog `NoPolicy`. |
| T2 | Endpoint bez deklaracije se odbija | [`ACC05_Route_without_metadata_is_fallback_denied`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L254) proverava fallback odbijanje. Kombinacija važećeg zahteva i legacy markera još nema direktan test. |
| T3 | Izuzetak, otkazivanje ili timeout evaluacije daju Deny | [`ACC05_PolicyIgnoringCancellation_StillReturnsDenyWithinTimeout`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L396) proverava čekanje engine-a. Zaustavljanje stvarne operacije adaptera ostaje nepotvrđeno. |
| T4 | Manipulacija ID-jem akcije ne menja politiku | [`ACC05_RandomActionStrings_NeverAllowedUnlessExactlyRegistered`](../../backend/Platform.Access.Tests/ActionIdFuzzTests.cs#L38) koristi fiksni seed. [`ACC05_InvalidOrUnknownAction_DeniedAsUnknownAction`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L77) proverava razlog odbijanja. |
| T5 | Drugi resurs ili vlasnik ne daju dozvolu | [`ACC08_Load_DescriptorForDifferentResource_Rejected`](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L355) proverava vezu opisa i zahteva. [`ACC08_OwnershipActionWithAnotherOwner_Denies`](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L142) proverava G7. Direktan HTTP slučaj sa stvarnom kompozicijom još nedostaje. |
| T6 | Autoritativni podaci dolaze iz hosta | [`ACC05_Client_supplied_identity_role_course_and_correlation_are_ignored`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L421) proverava HTTP granicu. Kombinovana provera kontekstualnih podataka kroz stvarnu politiku još nedostaje. |
| T7 | Odluka koristi serverski sat | [`ACC08_Pipeline_DeadlineBoundary_UsesServerClock`](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L128) proverava −1/0/+1 s u testnoj politici. Stvarni `attempt.create` i ugovor efektivnog roka sa Assignments nisu potvrđeni tim testom. |
| T8 | Nova odluka ponovo čita izvor | [`ACC08_GuardPipeline_MembershipRevokedBetweenDecisions_DenyNext`](../../backend/Platform.Access.Tests/Snapshots/GuardPipelineTests.cs#L98) proverava sledeću odluku nakon opoziva članstva. |
| T9 | Snapshot ograničava promene podataka tokom odluke | [`ACC08_Load_AttributesAreCopied_LaterSourceChangeDoesNotAffectSnapshot`](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L406) proverava kopiju mape atributa. Imutabilnost delegacija i atomarnost odluke sa upisom zahtevaju zasebnu proveru. |
| T10 | Odbijanje ne otkriva podatke o resursu | [`ACC05_Deny_does_not_call_handler_and_returns_generic_403`](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L211) proverava generički odgovor i izostanak izvršenja handlera. Ekvivalentnost javnih polja za tuđi i nepostojeći resurs ostaje neproverena. |
| T11 | Dijagnostika filtrira nedozvoljene vrednosti | [`PlatformApi_AuditOmitsCrLfAndLogsOnlySafeFailureFields`](../../backend/Platform.Access.Tests/Auditing/AccessAuditHostIntegrationTests.cs#L103) i [`UntrustedValues_AreNeverWrittenToTheLog`](../../backend/Platform.Access.Tests/Auditing/DecisionTraceAccessAuditWriterTests.cs#L146) proveravaju konkretne izlaze. Potpuna provera dnevnika i istorije nije obavljena. |
| T12 | Administratorski pristup zahteva odgovarajući grant | [`Engine_DeniesAdministratorWithoutGrant`](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L219) i [`ExpiredGrant_IsRejectedExactlyAtExpiry`](../../backend/Platform.Access.Tests/Grants/ElevatedGrantValidatorTests.cs#L60) potvrđuju izolovanu politiku i validator. Akcija u API-ju ostaje bez politike. |
| T13 | Servisni subjekt može koristiti samo predviđene akcije | Opšti [`ACC05_NoActionInCatalogWithoutPolicyIsEverAllowed_AllSubjectStates`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L169) potvrđuje fallback. Matrica konkretnih servisnih dozvola za `evaluation.task.process` još nedostaje. |
| T14 | Paralelni ugovori mogu imati različita pravila | [`ACC05_Every_real_route_has_exactly_one_access_requirement`](../../backend/Platform.Access.Tests/ApiEndpointCoverageTests.cs#L16) proverava metapodatke u testnom hostu. Obaveze izvan tog pipeline-a i usklađenost svih domenskih adaptera ostaju na vlasnicima. |
| T15 | Evaluacija i audit imaju vremenske i strukturne granice | [`ACC08_NodeCountAtLimit_AcceptedAndOneOver_Rejected`](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L198) i [`ACC05_AuditTimeoutCancelsWriterOperationAndPreservesDenial`](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L491) proveravaju granicu i očuvanje odluke. Kapacitet skladišta i operativna latencija ostaju nepotvrđeni. |
| T16 | Seed izvori se ograničavaju na Development | [`ACC08_ProductionHost_UsesEmptySourcesEvenWithFlag`](../../backend/Platform.Access.Tests/DevelopmentSourcesTests.cs#L84) pokriva ograničenje u izolovanom hostu. Pozitivna API kompozicija sa flagom ostaje blokirana konfliktom izvora. |
| T17 | Politike su nepromenljive posle kompozicije i audit nosi verziju | [`ACC05_Startup_FreezesActionAndPolicyRegistration`](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L399) i [`Deny_BecomesAccessDeniedWithCatalogDetails`](../../backend/Platform.Access.Tests/Auditing/AccessDeniedAuditMapperTests.cs#L30) proveravaju zamrzavanje i mapiranje verzije. Trajan zapis i dalje zavisi od Audit skladišta. |

### Preduslovi i ograničenja integracije

| Oblast | Ponašanje i obaveze integratora |
|---|---|
| Metapodaci laboratorije | Rute koriste `lab.draft.manage`. Host obezbeđuje članstvo i opis resursa za G6, kao i odgovarajući `IResourceAttributeResolver` za G7. Kada nedostaje snapshot opis, zahtev se odbija iako su podaci za G6 dostupni. [Deklaracija rute](../../backend/Platform.Api/Modules/Laboratories/Api/LaboratoryMetadataEndpoints.cs) · [Učitavanje konteksta](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs) |
| Obavezni G8 skup | [Kontekstualna politika](../../backend/Platform.Access/Infrastructure/Policies/ContextualAccessPolicy.cs) vraća G7 Permit bez skupa pravila. [`ACC08_AddContextualRules_AfterAddAccessControl_IsRejected`](../../backend/Platform.Access.Tests/Composition/ContextualPolicyRegistrationTests.cs#L68) proverava redosled registracije. Izostavljen obavezni skup nije obuhvaćen. |
| Pravila i seed | [Katalog pravila](../../backend/Platform.Access/Domain/Constants/ContextualAccessRules.cs) ima četiri skupa. `attempt.create` traži `AssignmentActive`, `Deadline` i `CourseArchived`, a [seed](../../backend/Platform.Access/Infrastructure/Development/AccessDevelopmentSeed.cs) koristi druga polja. Pravilo nema zabranu arhivirane laboratorije. `lab.read` i `lab.draft.manage` nemaju G8 skup za planirane provere stanja. `lab.revision.publish` i `assignment.manage` takođe nemaju G8 provere stanja u Access-u. Provere vlasničkih modula zahtevaju odvojeni dokaz. [`ACC08_AttemptCreate_UsesKnownSnapshotAttributes`](../../backend/Platform.Access.Tests/Rules/ContextualAccessRulesTests.cs#L64) proverava ID-jeve pravila. |
| Development izvori | [Program](../../backend/Platform.Api/Program.cs) dodaje Laboratories pre seed izvora. [LaboratoriesModule](../../backend/Platform.Api/Modules/Laboratories/LaboratoriesModule.cs) već registruje legacy resolver u Development-u, pa [zaštita od konflikta](../../backend/Platform.Access/Composition/AccessDevelopmentServiceCollectionExtensions.cs) odbija uključen flag. Izolovani testovi Development registracije ne dokazuju da se API sa flagom pokreće. |
| Osetljivi rezultati | API drži `results.sensitive.read` u `ActionsWithoutPolicy`, pa centralni engine za tu akciju vraća `NoPolicy`. Aktiviranje politike zahteva pouzdane izvore grantova i podataka o resursu, registraciju politike i uklanjanje izuzetka. [Registracija hosta](../../backend/Platform.Api/Program.cs) |
| Prenos traga u audit | [`DeniedDecisionWithTrace_LogsTheTraceForTheCorrelation`](../../backend/Platform.Access.Tests/Auditing/DecisionTraceAccessAuditWriterTests.cs#L78) neposredno prosleđuje trace dekoratoru. [Engine](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) izdvoji javni `AccessDecision` i zove overload bez trace-a. Nedostaje dokaz stvarnog prenosa od odluke do audit writer-a. Trajan upis privilegovanog `Allow` zahteva događaj u centralnom Audit ugovoru. |
| Snapshot i rad adaptera | Loader kopira mapu atributa i listu grantova. `CourseMembership.DelegatedActions` dolazi iz adaptera. Ugrađeni in-memory čitač zamrzava skup. Za druge izvore stabilnost tog skupa treba dokazati. Obična odluka koja prođe G6/G7 može čitati članstvo dva puta i pozvati čitač grantova. Latencija, konzistentnost između čitanja i kapacitet skladišta zavise od konkretnih adaptera i okruženja. [Loader](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs) |

## Demonstracija

Iz korena repozitorijuma:

```bash
dotnet build backend/Platform.Api/Platform.Api.csproj --configuration Release
ASPNETCORE_ENVIRONMENT=Development dotnet run \
  --project backend/Platform.Api/Platform.Api.csproj \
  --urls http://localhost:5080
```

U drugom terminalu:

```bash
curl http://localhost:5080/api/health
curl http://localhost:5080/api/access/demo-deny
```

Očekivano:

- `/api/health` vraća `status: "ok"`;
- `/api/access/demo-deny` vraća `Deny` sa razlogom `UnknownAction`.

Važno: razvojni demo endpoint je registrovan samo kada je okruženje `Development`:

```csharp
if (app.Environment.IsDevelopment())
{
    app.MapGet("/api/access/demo-deny", ...);
}
```

Ako se API pokrene bez `ASPNETCORE_ENVIRONMENT=Development`, `/api/health` će raditi, ali će `/api/access/demo-deny` vratiti `404 Not Found`. To znači da ruta nije registrovana, a ne da je autorizacija odbila zahtev.

Ovo je ACC-05 dijagnostika. Handler za `/api/access/demo-deny` vraća HTTP 200
sa internom odlukom za namensku nepoznatu akciju. Zaštićeni resursi koriste
generički middleware odgovor opisan u DFD-u 5. [Demo endpoint](../../backend/Platform.Api/Program.cs)

Za demonstraciju ACC-08 host mora da obezbedi usklađene izvore konteksta
i registraciju politika. Demonstracija obuhvata uspešan kursni zahtev i
odbijanje zahteva za drugi opseg ili resurs u istoj kompoziciji. U API hostu
flag `Access__DevelopmentSources=true` ulazi u konflikt sa ranije registrovanim
Laboratory resolverom. `scripts/access-demo.ps1` pokreće KT1 demonstraciju.
[Kompatibilna KT1 skripta](../../scripts/access-demo.ps1)