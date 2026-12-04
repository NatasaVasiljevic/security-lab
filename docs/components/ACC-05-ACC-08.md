# ACC-05 i ACC-08 — komponenta autorizacije

| Stavka | Vrednost |
|---|---|
| Tim | Tim 3 |
| Zahtevi | ACC-05, ACC-08 |
| Status | Dokument opisuje ACC-05 na ovoj grani. ACC-08 se isporučuje zasebno. |
| Projekat | `backend/Platform.Access` |
| Studenti | PR 1/2023 Živanović Jovana<br>PR 16/2023 Musli Danijel<br>PR 18/2023 Spasić Veljko<br>PR 30/2023 Pavlović Sara<br>PR 32/2023 Stanković Pavle<br>PR 53/2023 Matić Željana<br>PR 60/2023 Todorović Nikolina |

## Ugovor za druge module

Drugi moduli donose odluku o pristupu preko javnog ugovora `IAccessDecision`:

```csharp
ValueTask<AccessDecision> DecideAsync(
    AccessRequest request,
    CancellationToken cancellationToken = default);
```

`Allow` je dozvoljen samo kada registrovana politika eksplicitno vrati uspeh. Svaki drugi ishod je `Deny`. Pozivalac ne sme grešku, nedostajući podatak ili nepoznatu akciju tretirati kao dozvolu.

Ugovor trenutno obuhvata:

- `SubjectRef` — identitet i stanje naloga;
- `ResourceRef` — tip i identifikator resursa;
- `AccessRequest` — subjekt, akcija, resurs i korelacioni ID;
- `AccessDecision` — ishod, razlog, politika, verzija i korelacioni ID;
- `IActionCatalog` i `IAccessPolicyRegistry` — granice katalog/registar;
  `IAccessAuditWriter` — ugovor za Access audit adapter.
- `IResourceOwnershipResolver` — server-side granica za potvrdu vlasništva resursa.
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
Poziv se radi pre `AddAccessControl()` i `Build()`. Ulančani pozivi beleže
neuspelu registraciju za proveru pri pokretanju. Pozivalac koji sam obrađuje
grešku može koristiti `TryAddAccessAction<TPolicy>` ili `TryAddAccessPolicy<TPolicy>`.
One vraćaju `AccessResult`, sa `Error.Code` za duplikat, nepoznatu akciju,
neispravnu politiku ili zatvorenu registraciju. Neuspela registracija ne dodaje
akciju ni politiku. Nove akcije se dodaju uz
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
`public.catalog.read`, `account.status.change`, `system.config.manage`,
`results.sensitive.read` i `evaluation.task.process`. Izuzetak nije dozvola;
`public.info.read` nije izuzetak i ima registrovanu politiku.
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

Validacija i očekivane operativne greške koriste `AccessResult` ili
`AccessResult<T>`. `Error` je prisutan kada operacija ne uspe, a generički
rezultat nosi `Value` kada uspe. Odluke autorizacije ostaju `AccessDecision`.
Očekivane greške se vraćaju kao tipizirani rezultati. Na granicama frameworka
i postojećih adaptera obrađuju se izuzeci koje njihov ugovor može da proizvede.
[Issue #323](https://github.com/owlCoder/security-lab/issues/323)

API posle `Build()` proverava Access registracije, pokrivenost politikama i
vremenska ograničenja kroz `ValidateAccessConfiguration()`. Po mapiranju ruta
`ValidateAccessEndpoints()` proverava deklarisanu akciju i par tip resursa /
parametar rute. Ako provera ne uspe, API završava sa izlaznim kodom 1 pre
`RunAsync()`. Direktan poziv `StartAsync()` takođe je zaštićen. Kada validacija
ne uspe, Generic Host dobija neuspešan `Task` sa `AccessConfigurationException`
u fazi `StartingAsync()`, pre pokretanja servisa.

HTTP integracija je u namespace-u `Platform.Access.Middleware`. Ekstenzije
za rute, metapodaci i izvori subjekta grupisani su u `Middleware/Endpoints`,
`Middleware/Metadata` i `Middleware/Subjects`. DI registracija pripada
`Platform.Access.Composition`.

Registracija zavisnosti je deo `Platform.Access/Composition`. `Program.cs`
poziva `AddAccessControl()`; identitetske, Authoring i Revision akcije/politike
registruje kroz javni composition API pre `Build()`. `AccessControlMiddleware`
se izvršava pre `SessionCheckMiddleware`. Access subject provider je
`IdentitySessionSubjectProvider` za session-bound akcije, dok
`RevisionSessionSubjectProvider` dodatno validira sesiju i status naloga na
revision rutama. Ostale akcije koriste unutrašnji provider, podrazumevano
`AnonymousAccessSubjectProvider`; Authoring rute koriste
`AuthoringAccessSubjectProvider` i validiranu sesiju. `SessionCheckMiddleware`
ponovo proverava sesiju pre endpoint-a gde se primenjuje. Razvojni header nije
izvor Access identiteta.

Auth login/logout i health su eksplicitno javne rute. `/api/auth/me` je javna
samo za centralni Access sloj, ali i dalje zahteva validnu sesiju kroz
`SessionCheckMiddleware`. Administratorske, kreiranje naloga, Authoring i
Revision rute koriste `RequireAccess`. Legacy delegation marker nikada ne
dozvoljava prolaz; rute sa markerom, bez zahteva ili sa više/konfliktnim
zahtevima se odbijaju. Odbijanja pre evaluacije politike se takođe šalju na
audit.

Fail-closed tok:

1. nema subjekta → `Unauthenticated`;
2. nalog nije aktivan → `AccountNotActive`;
3. akcija nije validna ili registrovana → `UnknownAction`;
4. politika ne postoji → `NoPolicy`;
5. politika odbije zahtev → `PolicyDenied`;
6. greška zavisnosti, interni timeout ili otkazivanje evaluacije → `PolicyError`;
7. neusklađen scope ili tip resursa → `PolicyError`;
8. samo uspešna politika može vratiti `Allow`.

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
prosleđuje EF Core komandi. Timeout ili neuspešan/nepotpun zapis ne menja
odluku o pristupu ili HTTP status odbijanja. Jedan neuspešan zapis emituje tačno
jedan `LogError` sa stabilnim EventId `access.audit.lost`; sadržaj obuhvata
samo tip događaja, status i correlation ID, nikada exception, identitet
subjekta, akciju ili rejection detalje. Kada je klijent prekinuo zahtev,
Audit operacija se i dalje može izvršavati do nezavisnog timeout-a.

Prema D6, svaki obavezni `access.denied` događaj se šalje pojedinačno; nema
agregacije ni uzorkovanja. Kapacitet baze i održiva stopa upisa nisu potvrđeni
ovom izmenom: produkciono opterećenje nije testirano i nema tvrdnje o
performansama. Potrebna je koordinacija Tima 3 i Tima 12 (Audit/skladište) za
reprezentativnu proveru opterećenja i kapaciteta pre takve tvrdnje. Eventualna
promena koja odbacuje ili agregira obavezne događaje zahteva zasebnu odluku
vlasnika D6.

Uspešne Access odluke se trenutno ne upisuju kao Access audit događaj: Audit
katalog prihvata `AccessDenied`, ali nema odgovarajući događaj za odluku
`Allow`. Do izmene vlasničkog ugovora `Platform.Audit`, dozvole se ne smeju
mapirati na događaj odbijanja.

`LoggerAccessAuditWriter` je lokalni fallback preko host `ILogger` ugovora. Centralni
`Platform.Audit` ugovor je integrisan za odbijanja kroz `CentralAccessAuditWriter`;
za uspešne odluke još nije definisan odgovarajući Audit event. Testovi koriste eksplicitne recording/throwing
audit fake-ove za proveru upisa i grešaka na granici zavisnosti. `EmptyMembershipReader`
i `EmptyResourceDescriptorResolver` ostaju namerni fail-closed fallback-i za slučaj
da domenski adapteri nisu registrovani; ne predstavljaju placeholder poslovnu
logiku i ne mogu odobriti zahtev.

`AddAccessControl()` registruje katalog, policy registry i decision engine kao
singleton komponente. API host registruje `CentralAccessAuditWriter` kao
`IAccessAuditWriter`; minimalni hostovi zadržavaju logger fallback. Politike i membership/resource readere
moraju biti singleton-safe. DI kreirani katalog/registar se zamrzavaju pre
prvog zahteva; moduli koriste isključivo `AddAccessAction`/`AddAccessPolicy`
pre `Build()`.
Audit loggers koriste host
logger kada je dostupan, a `NullLogger` fallback u minimalnim kontejnerima; modul
ne konfiguriše globalni logging hosta.

Za `attempt.read` i `attempt.submit` politika zahteva server-side potvrdu vlasništva.
Ako resolver vlasništva nije dostupan ili ne potvrdi vlasnika, pristup se odbija.
Ownership adapter je pripremljen kroz `IResourceOwnershipResolver`; konkretni domenski
moduli treba da ga obezbede kroz dogovorenu integraciju.

## Dijagram arhitekture

```mermaid
flowchart TB
  CLIENT["Klijent"] --> ROUTING["HTTP rutiranje"]
  ROUTING --> ACM["AccessControlMiddleware"]
  ENDPOINT_META["Endpoint metapodaci<br/>RequireAccess action/resurs"] --> ACM
  ACM -->|"endpoint nije pronađen"| NEXT["Nastavak pipeline-a bez Access odluke"]

  subgraph IDENTITY["Identifikacija subjekta"]
    ACM --> SUBJECT_PROVIDER["IAccessSubjectProvider"]
    SUBJECT_PROVIDER --> SUBJECT["SubjectRef ili null"]
  end
  ACM --> REQUEST["AccessRequest"]
  SUBJECT --> REQUEST

  subgraph DECISION_FLOW["Odluka o pristupu"]
    REQUEST --> DECISION["DefaultDenyAccessDecision"]
    DECISION --> CATALOG["IActionCatalog"]
    CATALOG --> DECISION
    DECISION --> REGISTRY["IAccessPolicyRegistry"]
    REGISTRY --> POLICY["IAccessPolicy"]
    POLICY --> RESOLVERS["Membership / resource resolvers"]
    RESOLVERS --> POLICY
    POLICY --> DECISION
  end

  subgraph CONFIGURATION["Konfiguracija i startup"]
    ACTIONS["Centralne i dodatno registrovane akcije"] --> CATALOG
    POLICIES["Ugrađene i dodatno registrovane politike"] --> REGISTRY
    CATALOG --> STARTUP["Startup konfiguraciona validacija"]
    REGISTRY --> STARTUP
  end
  DECISION --> ACM

  subgraph AUDIT_FLOW["Audit odbijanja"]
    DECISION --> AUDIT_ADAPTER["IAccessAuditWriter"]
    ACM -->|"odbijanja pre evaluacije"| AUDIT_ADAPTER
    AUDIT_ADAPTER --> WRITER_BINDING["Audit writer registrovan u hostu"]
    WRITER_BINDING -->|"API host"| CENTRAL_AUDIT["CentralAccessAuditWriter"]
    CENTRAL_AUDIT -->|"samo Deny"| TRUSTED_AUDIT["ITrustedAuditWriter"]
    WRITER_BINDING -->|"logger fallback host"| LOGGER_WRITER["LoggerAccessAuditWriter"]
    LOGGER_WRITER --> LOG["Host logger"]
  end

  subgraph RESPONSE_FLOW["Nastavak zahteva i odgovor"]
    NEXT --> SESSION
    ACM -->|"Allow"| SESSION["SessionCheckMiddleware<br/>gde je registrovan"]
    SESSION --> ENDPOINT["Endpoint"]
    ACM -->|"Deny"| RESPONSE["Access ProblemDetails<br/>401/403"]
    SESSION -->|"nevažeća sesija"| SESSION_FAILURE["401 status<br/>bez Access ProblemDetails"]
    RESPONSE --> CLIENT
    SESSION_FAILURE --> CLIENT
    ENDPOINT --> CLIENT
  end
```

Definicije kataloga se validiraju pri njegovoj izgradnji. Pri pokretanju se
katalog i registar zamrzavaju, a zatim se proveravaju pokrivenost politika i
izuzeci; konfiguraciona greška prekida pokretanje. U API hostu audit adapter je
centralni; drugi hostovi mogu koristiti logger fallback. Session middleware je
posle Access middleware-a u API pipeline-u.

## Dijagrami toka podataka

### 1. Konfiguracioni podaci

```mermaid
flowchart TB
  ACTION_DEFS["AccessActions.All<br/>dodatne ActionDefinition"] --> CATALOG_VALIDATION["Validacija ID-a, scope-a,<br/>resource type-a, duplikata<br/>i obaveznih akcija"]
  CATALOG_VALIDATION --> CATALOG["InMemoryActionCatalog"]
  POLICY_DEFS["CourseRolePolicies.All<br/>AddAccessPolicy registracije"] --> REGISTRY["InMemoryAccessPolicyRegistry"]
  ADD_ACTION["AddAccessAction registracije"] --> CATALOG_VALIDATION
  ADD_ACTION --> REGISTRY
  CONFIG["AccessConfigurationOptions"] --> STARTUP["AccessConfigurationStartupCheck"]
  CATALOG --> STARTUP
  REGISTRY --> STARTUP
  STARTUP --> FREEZE["Zamrzavanje registra i kataloga"]
  FREEZE --> VALIDATE["AccessConfigurationValidator.Validate"]
  VALIDATE -->|"validno"| READY["Katalog/registar spremni"]
  VALIDATE -->|"konfiguracija ne prolazi validaciju"| CONFIG_ERROR["Tipizirana greška<br/>API se ne pokreće"]
  READY -->|"akcija bez politike, uz eksplicitni izuzetak"| NO_POLICY["Runtime odluka: NoPolicy"]
```

### 2. HTTP zahtev i AccessRequest

```mermaid
flowchart TB
  CLIENT["Klijent"] -->|"HTTP zahtev + mogući session cookie"| ROUTING["UseRouting"]
  ROUTING -->|"HttpContext sa endpoint-om i route vrednostima"| ACM["AccessControlMiddleware"]
  ACM --> META_CHECK["Provera Access metapodataka"]
  META_CHECK -->|"tačno jedan RequireAccess;<br/>nije public/delegated"| SUBJECT_LOOKUP["IAccessSubjectProvider.GetSubjectAsync"]
  META_CHECK -->|"nedostaje/više zahteva,<br/>public ili delegated"| EARLY_DENY["Pre-decision Deny"]
  SUBJECT_LOOKUP --> AUTHORING_PROVIDER["AuthoringAccessSubjectProvider"]
  AUTHORING_PROVIDER -->|"Authoring akcija"| AUTHORING_RESOLVER["AuthoringSession resolver"]
  AUTHORING_RESOLVER -->|"validirana sesija ili null"| SUBJECT_RESULT
  AUTHORING_PROVIDER -->|"ostale rute"| REVISION_PROVIDER["RevisionSessionSubjectProvider<br/>dekorator"]
  REVISION_PROVIDER -->|"revision ruta: session cookie"| SESSION_MANAGER["ISessionManager.ValidateAsync"]
  SESSION_MANAGER -->|"validna aktivna sesija"| ACCOUNT_READER["IAccountStatusReader.FindAsync"]
  ACCOUNT_READER -->|"nalog Active + validan user ID"| SUBJECT["SubjectRef(user ID, Active)"]
  SESSION_MANAGER -->|"nema/nevažeća/neaktivna sesija"| NO_SUBJECT["null subject"]
  ACCOUNT_READER -->|"nalog nedostaje ili nije Active"| NO_SUBJECT
  REVISION_PROVIDER -->|"ostale rute"| IDENTITY_PROVIDER["IdentitySessionSubjectProvider"]
  IDENTITY_PROVIDER -->|"session-bound akcija"| SESSION_MANAGER
  IDENTITY_PROVIDER -->|"ostale akcije: inner provider"| INNER["AnonymousAccessSubjectProvider"]
  INNER -->|"SubjectRef ili null"| SUBJECT_RESULT["Subject provider rezultat"]
  SUBJECT --> SUBJECT_RESULT
  NO_SUBJECT --> SUBJECT_RESULT
  SUBJECT_RESULT -->|"SubjectRef ili null"| ACM
  ACM --> ACTION_CHECK["Validacija ActionId"]
  SUBJECT_LOOKUP -->|"izuzetak"| EARLY_DENY
  ACTION_CHECK -->|"nevažeći action ID"| EARLY_DENY
  ACTION_CHECK -->|"validno"| RESOURCE_CHECK["Izgradnja ResourceRef"]
  RESOURCE_CHECK -->|"resource type + ID iz route parametra;<br/>provera i normalizacija"| RESOURCE["ResourceRef ili null"]
  RESOURCE_CHECK -->|"loš metadata/route ID"| EARLY_DENY
  RESOURCE --> REQUEST["AccessRequest<br/>subject, action, resource, correlationId"]
  ACM -->|"SubjectRef ili null"| REQUEST
  ACTION_CHECK -->|"action"| REQUEST
  ACM -->|"TraceIdentifier"| REQUEST
  EARLY_DENY -->|"middleware pravi AccessRequest<br/>sa dostupnim podacima"| EARLY_REQUEST["AccessRequest (može biti nepotpun)"]
  EARLY_DENY -->|"Deny: PolicyError"| EARLY_DECISION["AccessDecision"]
```

### 3. Podaci odluke i politike

```mermaid
flowchart TB
  REQUEST["AccessRequest<br/>subject, action, resource, correlationId"] --> ENGINE["DefaultDenyAccessDecision"]
  ENGINE -->|"action ID"| CATALOG["IActionCatalog"]
  CATALOG -->|"nema akcije"| UNKNOWN["Deny: UnknownAction"]
  CATALOG -->|"startup-validirana ActionDefinition"| CHECKS["Provera scope/resursa/subjekta"]
  REQUEST --> CHECKS
  CHECKS -->|"nevažeći scope ili resource type"| INVALID["Deny: PolicyError"]
  CHECKS -->|"osim Public: subject null/neaktivan"| UNAUTH["Deny: Unauthenticated / AccountNotActive"]
  CHECKS -->|"validno"| REGISTRY["IAccessPolicyRegistry"]
  REGISTRY -->|"nema politike"| NO_POLICY["Deny: NoPolicy"]
  REGISTRY -->|"politika postoji"| POLICY_CHECK["Provera policy Id/version"]
  POLICY_CHECK -->|"nedostaje Id/version"| INVALID
  POLICY_CHECK -->|"validna politika + AccessRequest"| POLICY["IAccessPolicy<br/>npr. CourseRoleAccessPolicy"]
  POLICY -->|"ResourceRef"| RESOLVER["IResourceDescriptorResolver<br/>(mora i IResourceOwnershipResolver<br/>kad se traži vlasništvo)"]
  RESOLVER -->|"course ID / owner ID"| POLICY
  POLICY -->|"account ID + course ID"| MEMBERSHIP["IMembershipReader"]
  MEMBERSHIP -->|"account/course ID, Active status,<br/>role i delegated actions"| POLICY
  POLICY -->|"true"| ALLOW["Allow"]
  POLICY -->|"false"| DENY["Deny: PolicyDenied"]
  POLICY -->|"izuzetak/PolicyTimeout 2 s"| INVALID
  ENGINE -->|"greška evaluacije, policy timeout ili cancellation<br/>(PolicyError; middleware token nakon 3 s)"| INVALID
  UNKNOWN --> RESULT["AccessDecision<br/>outcome, reason, policyId/version,<br/>correlationId"]
  INVALID --> RESULT
  UNAUTH --> RESULT
  NO_POLICY --> RESULT
  ALLOW --> RESULT
  DENY --> RESULT
```

### 4. Audit podaci

```mermaid
flowchart TB
  ENGINE["Decision engine"] -->|"AccessRequest + AccessDecision<br/>za svaki ishod"| AUDIT["IAccessAuditWriter"]
  EARLY["Middleware denial pre decision-a"] -->|"AccessRequest + Deny"| AUDIT
  AUDIT -->|"Allow"| IGNORE["Central adapter ga ignoriše"]
  AUDIT -->|"Deny"| CENTRAL["CentralAccessAuditWriter"]
  CENTRAL --> MAPPER["AccessDeniedAuditMapper"]
  MAPPER -->|"draft: denialReason, valid action/policy/version;<br/>context: actor + decision.CorrelationId; bez ResourceRef"| TRUSTED["ITrustedAuditWriter"]
  TRUSTED -->|"nije zabeležen"| LOST["LogError: access.audit.lost<br/>tip događaja, status, correlation ID"]
  CENTRAL -->|"greška"| CALLER["Pozivalac"]
  CALLER -->|"engine i middleware pre-decision audit:<br/>AccessDecisionOptions.AuditTimeout"| LOG["ILogger; odluka ostaje Deny"]
  AUDIT -->|"samo kada je fallback registrovan"| FALLBACK["LoggerAccessAuditWriter"]
  FALLBACK -->|"loguje samo Deny"| LOG
```

### 5. Rezultat HTTP obrade

```mermaid
flowchart TB
  ACM["AccessControlMiddleware"] -->|"decision Allow"| NEXT["_next"]
  NEXT --> SESSION["SessionCheckMiddleware"]
  SESSION -->|"sesija validna / AllowAnonymous /<br/>Development bypass rute"| ENDPOINT["Endpoint"]
  SESSION -->|"sesija nedostaje ili nevažeća"| SESSION_401["401 status"]
  ACM -->|"metadata gate rejection /<br/>neuspešno učitavanje subjekta"| FORBIDDEN["403 ProblemDetails"]
  ACM --> STATUS["Status za action/resource grešku<br/>ili Access Deny"]
  STATUS -->|"subject null ili Unauthenticated"| UNAUTH["401 ProblemDetails"]
  STATUS -->|"subject postoji i drugi Deny razlog"| FORBIDDEN
  UNAUTH --> RESPONSE["correlationId; bez razloga/resursa"]
  FORBIDDEN --> RESPONSE
  RESPONSE --> CLIENT["HTTP odgovor"]
  SESSION_401 --> CLIENT
  ENDPOINT --> CLIENT
```

`AccessProblemDetailsWriter` vraća 401 za neautentifikovanog subjekta, a inače
403, sa `correlationId` bez detalja odluke. `SessionCheckMiddleware` može
postaviti 401 nakon dozvoljene Access odluke; taj odgovor nije ProblemDetails
koji formira Access middleware.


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

Ovim se proveravaju pokretanje API-ja i početni ACC-05 tok. Demo ruta je samo razvojna i namerno nije dostupna u produkciji.