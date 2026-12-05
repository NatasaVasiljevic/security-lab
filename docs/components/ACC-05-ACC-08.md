# ACC-05 i ACC-08 — komponenta autorizacije

| Stavka | Vrednost |
|---|---|
| Tim | Tim 3 |
| Zahtevi | ACC-05, ACC-08 |
| Status | ACC-05 je implementiran. ACC-08 je u završnoj fazi integracije.  |
| Projekat | [`backend/Platform.Access`](../../backend/Platform.Access/Platform.Access.csproj) |
| Studenti | PR 1/2023 Živanović Jovana<br>PR 16/2023 Musli Danijel<br>PR 18/2023 Spasić Veljko<br>PR 30/2023 Pavlović Sara<br>PR 32/2023 Stanković Pavle<br>PR 53/2023 Matić Željana<br>PR 60/2023 Todorović Nikolina |
---
<details>
<summary><strong>Ugovor za druge module</strong></summary>

## Ugovor za druge module

Drugi moduli donose odluku o pristupu preko javnog ugovora `IAccessDecision`:

```csharp
ValueTask<AccessDecision> DecideAsync(
    AccessRequest request,
    CancellationToken cancellationToken = default);
```

`Allow` je dozvoljen samo kada registrovana politika eksplicitno vrati uspeh. Svaki drugi ishod je `Deny`. Pozivalac ne sme grešku, nedostajući podatak ili nepoznatu akciju tretirati kao dozvolu.

Ugovor obuhvata sledeće tipove.

- `SubjectRef` — identitet, stanje naloga i serverski utvrđena sistemska uloga;
- `ResourceRef` — tip i identifikator resursa;
- `AccessRequest` — subjekt, akcija, resurs i korelacioni ID;
- `AccessDecision` — ishod, razlog, politika, verzija i korelacioni ID. Strukturisana politika pri važećem `Permit` može preneti opcione `GrantId` i `CourseId`. Results politika prenosi izabrani grant i kurs koji je proverila. Odbijanja nemaju te vrednosti.
- `IActionCatalog` i `IAccessPolicyRegistry` — granice katalog/registar;
  `IAccessAuditWriter` — ugovor za Access audit adapter.
- `IMembershipReader`, `IResourceDescriptorResolver` i `IResourceOwnershipResolver` — server-side izvori za G6.
- `IResourceAttributeResolver`, `IElevatedGrantReader` i `TimeProvider` — izvori resursa, grantova i vremena za snapshot.
- `ICourseStatusAttributeReader` — opcioni serverski izvor za `attempt.create` i `assignment.manage`. Loader učitava stanje kursa iz potvrđenog opisa dodele i vrednost upisuje u snapshot.
- `IEvaluationSnapshotLoader.LoadAsync` — vraća `AccessResult<EvaluationSnapshot>`. Uspešan snapshot može sadržati odsutan resurs ili članstvo. Greška izvora, nepodudaranje identifikatora ili otkazivanje imaju zaseban ishod i ne koriste se kao kontekst za odobravanje.
- `IAccessSubjectProvider` — server-side izvor subjekta za ASP.NET middleware.

`IActionCatalog` izlaže tipizovane `ActionDefinition` zapise.

</details>

<details>
<summary><strong>Tok autorizacije</strong></summary>

## Tok autorizacije

```mermaid
flowchart TB
  HTTP["HTTP zahtev"] --> MW["Access middleware"]
  HOST["Katalog, politike i serverski izvori"] --> ENGINE["Centralna odluka"]
  MW --> ENGINE
  ENGINE -->|"Allow"| NEXT["Nastavak do handlera"]
  ENGINE -->|"Deny"| RESPONSE["Generički HTTP odgovor"]
  ENGINE -.-> AUDIT["Audit odluke"]
  MW -.->|"Rano odbijanje"| AUDIT
```

Pregled prikazuje rute sa Access metapodacima. Provere sesije i CSRF-a
mogu završiti zahtev pre Access-a.

Middleware uzima akciju i tip resursa iz metapodataka rute. ID iz rute služi
kao selektor, a identitet i kontekst dolaze sa servera. Ruta sa nedostajućim,
višestrukim ili legacy Access metapodacima se odbija. Samo eksplicitni uspeh
registrovane politike daje dozvolu.

### Kursne politike

```mermaid
flowchart TB
  G6["G6 · uloga i veza sa kursom"] --> SNAP["Snapshot iz serverskih izvora"]
  SNAP --> G7["G7 · opseg i vlasništvo"]
  G7 -->|"Postoji skup pravila"| G8["G8 · pravila akcije"]
  G7 -->|"Skup ne postoji i nije obavezan"| ALLOW["Allow"]
  G8 -->|"Pravila ispunjena"| ALLOW
```

Dijagram prikazuje put do dozvole. Odbijanje provere, kvar izvora ili
nedostajući obavezni podatak zaustavlja tok. Za `attempt.create` G8 proverava
aktivnu i dostupnu dodelu, uključiv efektivni rok po studentu, limit pokušaja
i stanje kursa i laboratorije. Posle roka potreban je eksplicitan
`AllowStartAfterDeadline` i dostupna dodela. `assignment.manage` takođe
zahteva aktivan kurs. Za obe akcije snapshot koristi autoritativan status
kursa kada je njegov čitač registrovan.
Odsutna, nepoznata ili pogrešno tipizirana vrednost sprečava dozvolu. Za
`attempt.submit` zahteva `InProgress`, a za `attempt.read.course` i
`attempt.review` zahteva `AwaitingManualReview`. Za svih pet akcija
nedostajući G8 skup sprečava start i daje `PolicyError` pri evaluaciji.
[Pravila akcija](../../backend/Platform.Access/Application/Rules/ContextualAccessRules.cs)

ATT adapter prosleđuje imenovano stanje pokušaja iz vlasničkog izvora.
[ATT ugovor](../../backend/Platform.Api/Modules/Access/Contracts.cs)

### HTTP odgovor

Access vraća generički `401` kada nedostaje pouzdan subjekt i `403` za
odbijanje ovlašćenja. Odgovor sadrži korelaciju i `Cache-Control: no-store`.
Handler se izvršava samo posle dozvole. Host može završiti zahtev ranijom
proverom sesije ili CSRF-a. Označene ADM/ACC-04 rute mogu premapirati Access
`403` u `404 RESOURCE_UNAVAILABLE`. Nedostupnost identitetskog izvora može
dati `503`. Interna odluka i Access audit prethode premapiranju.
[API pipeline](../../backend/Platform.Api/Program.cs) · [HTTP odgovor](../../backend/Platform.Access/Middleware/AccessProblemDetailsWriter.cs) · [ADM/ACC-04 mapiranje](../../backend/Platform.Api/Modules/Administration/Api/AdministrationResponseMiddleware.cs)

### Audit

Access šalje pojedinačne `access.denied` zapise za odbijanja koja obradi.
Upis koristi nezavisan rok. Neuspeh ili izostanak potvrde daje alarm
`access.audit.lost` uz očuvanu odluku. Potvrđeni zapis i dijagnostički
trag privilegovanog `Allow` su odvojeni izlazi. Interni razlog i
`GrantId` ne ulaze u Access HTTP odgovor.
[Centralni adapter](../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs) · [Audit ugovor](audit/CONTRACTS.md)

</details>

<details>
<summary><strong>Demonstracija</strong></summary>

## Demonstracija

Preduslovi: .NET 10 SDK, PowerShell 7 (`pwsh`) za demo skriptu, `curl` na
Linuxu/macOS-u za HTTP provere, slobodan port 5080 i dva terminala otvorena u
korenu repozitorijuma. Proveriti da lokalna podešavanja ili aktivni procesi ne
postavljaju drugačije vrednosti za promenljive navedene ispod.

API se pokreće bez launch profila i sa oba environment ključa eksplicitno
postavljena na `Development`. Sintaksa zavisi od ljuske.

### Linux/macOS (Bash, Zsh ili fish)

U prvom terminalu pokrenuti razvojni API i ostaviti ga aktivnim. `env` oblik
radi u Bash, Zsh i fish ljuskama.

```sh
env DOTNET_ENVIRONMENT=Development \
    ASPNETCORE_ENVIRONMENT=Development \
    Access__DevelopmentSources=true \
    CourseworkAttempts__Enabled=false \
    dotnet run --no-launch-profile --project backend/Platform.Api/Platform.Api.csproj -- --urls http://localhost:5080
```

### Windows (PowerShell 7)

```powershell
$env:DOTNET_ENVIRONMENT = 'Development'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:Access__DevelopmentSources = 'true'
$env:CourseworkAttempts__Enabled = 'false'

dotnet run --no-launch-profile --project backend/Platform.Api/Platform.Api.csproj -- --urls http://localhost:5080
```

Za ovu demonstraciju ACC-04 runtime treba da bude isključen. Njegov ATT
atributni resolver je u konfliktu sa ACC-08 probnim izvorom za `attempt`.
[Development kompozicija](../../backend/Platform.Access/Composition/AccessDevelopmentServiceCollectionExtensions.cs) · [ACC-04 registracija](../../backend/Platform.Api/Modules/Access/Api/AttemptEndpoints.cs)

### ACC-08 i ACC-05 · Development demo centralne odluke

Demo skripta zahteva PowerShell 7 (`pwsh`), koji je dostupan na Windowsu,
Linuxu i macOS-u. U drugom terminalu, iz korena repozitorijuma, pokrenuti:

Linux/macOS (Bash, Zsh ili fish):

```sh
pwsh -NoProfile -File ./scripts/acc08-demo.ps1 -BaseUrl http://localhost:5080
```

Windows (PowerShell 7):

```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File ./scripts/acc08-demo.ps1 -BaseUrl http://localhost:5080
```

`-ExecutionPolicy Bypass` važi samo za ovaj `pwsh` proces; ne menja trajno
sistemsku politiku i ne može nadjačati Group Policy.


ACC-08 rute u režimu `Development` sa `Access__DevelopmentSources=true` koriste sintetičke persone bez sesije. Svaka ruta ima `RequireAccess` i prolazi kroz centralnu odluku. Predaja, objava i kreiranje prikazuju odluku nad probnim resursom bez poslovnog upisa. Odvojeni ACC-04 HTTPS demo koristi `Access__DevelopmentSources=false`, `CourseworkAttempts__Enabled=true`, stvarnu sesiju i testni ATT provider. Pokreće se iz korena komandom `pwsh -NoProfile -File scripts/demo-coursework-live.ps1 -AttemptDemo`. [Demo rute](../../backend/Platform.Api/Modules/Access/Development/Acc08DevelopmentEndpoints.cs) · [ACC-04 konfiguracija](coursework/KT2.md#acc-04-actual-provider-boundary-remains-open)

ACC-08 demo proverava samostalnu ispravnost modula `Platform.Access` nad sintetičkim podacima; 

Skripta proverava 40 scenarija za 11 akcija, uključujući isti LAB zahtev za nastavnika svog i drugog kursa. Za Allow proverava HTTP 200, ishod, tačan ID akcije, tip i ID resursa. Za Deny čita generički JSON odgovor kao tekst ili kao niz UTF-8 bajtova i poredi korelaciju u telu i zaglavlju. Svaki zahtev ima rok od 10 s. G8 scenariji uključuju individualno produženje, dozvoljeni kasni start, nedostupan brojač i limit pokušaja, arhiviranu dodelu i laboratoriju i zabranu upravljanja dodelom u arhiviranom kursu. Očekivani isečak izlaza živog demoa.

```text
PASS Student reads own attempt : HTTP 200
PASS Classmate cannot read another student's attempt : HTTP 403
PASS Assistant with delegated review allowed : HTTP 200
PASS Assistant cannot review a submitted attempt : HTTP 403
PASS Owner submits an in-progress attempt : HTTP 200
PASS Owner cannot resubmit a submitted attempt : HTTP 403
PASS Unknown persona denied : HTTP 401
```

Izlaz živog ACC-08 demoa još nije prikupljen. HTTP regresioni test koristi istu Development kompoziciju bez sesije i proverava dozvolu predaje i odbijanje tuđeg čitanja. [ACC-08 skripta](../../scripts/acc08-demo.ps1) · [Demo HTTP test](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L239) · [G8 testovi](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs#L61)

Za proveru integrisanog kandidata iz korena repozitorijuma pokrenuti naredbe uz dostupnu PostgreSQL testnu infrastrukturu.

```powershell
dotnet build backend/SecurityLab.slnx --configuration Release
pwsh -NoLogo -NoProfile -File scripts/audit/test-postgres.ps1 -NoBuild
pwsh -NoLogo -NoProfile -File scripts/test-coursework-postgres.ps1
dotnet test backend/Platform.Membership.Tests/Platform.Membership.Tests.csproj -c Release --no-build --filter FullyQualifiedName~DelegatedAuditReadHttpTests
```

#### ACC-08 razvojni podaci

Demo koristi sintetičko članstvo i resurse iz [#299](https://github.com/owlCoder/security-lab/issues/299).
Vezani student dobija svoj brojač i individualni rok ako postoji. Drugi
student na istom kursu dobija osnovni rok i nema tuđi brojač. Odsutan
brojač ostaje odsutan. Demo prikazuje odluku nad probnim podacima u
memoriji. Za automatsko popunjavanje razvojne baze koristiti uputstvo
iz README-a.
[Probni podaci](../../backend/Platform.Access/Infrastructure/Development/AccessDevelopmentSeed.cs) · [Test studentskih činjenica](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L269) · [Priprema baze i seed](../../README.md#5-reset-the-labvisibility-demo-data-aut-04aut-07)

### Izvršavanje i status dokaza

U dostavljenom lokalnom CI-ju prošli su Release, 830 Access testova i
PostgreSQL koraci za Audit i Coursework. Imenovani testovi potvrđuju stvarne
ACC-04 rute uz ATT dvojnik, trajni korelisani PostgreSQL zapis za odbijeni
PUT i Production `Deny / NoPolicy` za Results. Zapis CI-ja nema oznaku
revizije ni izlaz izvršavanja živog ACC-08 demoa. Pri prihvatu sačuvati izlaz
40 provera uz SHA i konfiguraciju.
[ACC-04 dokaz](../../backend/Platform.Access.Tests/Middleware/Acc08RealAttemptHttpRouteTests.cs) · [Production Results](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadProductionHostTests.cs) · [Status integracije](https://github.com/owlCoder/security-lab/issues/307)

Za reprodukciju trajnog `access.denied` dokaza potreban je testni PostgreSQL
sa podešenim `AUDIT_TEST_RUNTIME_CONNECTION_STRING`. Probna ruta potvrđuje
korelaciju javnog 403 sa jednim audit redom. Odvojeni ACC-04 PUT test koristi
`CourseworkAttempts:Enabled=true`, `Access:DevelopmentSources=false` i ATT
dvojnik. Potvrđuje generički 404, isti correlation ID u odgovoru i zapisu i
izostanak uspešnog događaja, čitanja odgovora i upisa.
[PostgreSQL 403](../../backend/Platform.Access.Tests/Auditing/AccessAuditHostIntegrationTests.cs#L218) · [ACC-04 PUT](../../backend/Platform.Access.Tests/Middleware/Acc08RealAttemptHttpRouteTests.cs#L148)

</details>

## Bezbednost

<details>
<summary><strong>Bezbednosna analiza</strong></summary>

### Bezbednosna analiza

| Kontrola | Primer provere |
|---|---|
| Podrazumevano odbijanje | [Akcija bez politike](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L278) |
| Generički HTTP odgovor | [HTTP 403 bez izvršenja handlera](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L217) |
| Vlasništvo | [Tuđi pokušaj na istom kursu](../../backend/Platform.Access.Tests/DevelopmentAttributeResolverTests.cs#L224) |
| Kontekstualna pravila | [Rok i limit pokušaja](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs#L61) |
| Očuvanje odluke pri grešci audita | [Istek vremena pri upisu](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L510) |

Detaljni testovi i granice produkcione integracije navedeni su u nastavku.
Dokazi za stvarne rute i razvojne scenarije su u [matrici akcija](#izvori-i-dokazi-po-akciji).

<details>
<summary><strong>ACC-05 — podrazumevano odbijanje i HTTP granica</strong></summary>

#### ACC-05 — podrazumevano odbijanje i HTTP granica

| Kontrola | Kod | Testovi |
|---|---|---|
| Nepoznata, prazna ili nevažeća akcija daje `UnknownAction`. Provera koristi tačan ID iz kataloga. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs), [`ActionId`](../../backend/Platform.Access/Domain/ValueObjects/ActionId.cs) | [Test 1](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L79 "ACC05_InvalidOrUnknownAction_DeniedAsUnknownAction"), [Test 2](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L91 "ACC05_NullAction_DeniedAsUnknownAction"), [Test 3](../../backend/Platform.Access.Tests/ActionIdFuzzTests.cs#L38 "ACC05_RandomActionStrings_NeverAllowedUnlessExactlyRegistered") |
| Poznata akcija bez politike daje `NoPolicy` za sve testirane tipove subjekta, uključujući javnu akciju. Isto važi kad registar prijavi politiku, a vrati null. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | [Test 1](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L171 "ACC05_NoActionInCatalogWithoutPolicyIsEverAllowed_AllSubjectStates"), [Test 2](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L278 "ACC05_PublicActionWithoutPolicy_StillDenied"), [Test 3](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L215 "ACC05_RegistryReportsFoundButReturnsNull_DeniedAsNoPolicy") |
| Samo eksplicitni permit daje pristup. Odbijanje politike, neodređen, null, nepoznat ili kontradiktoran rezultat daju Deny. Politika ne može da predstavi svoj razlog kao razlog rezervisan za engine. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | [Test 1](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L305 "ACC05_PolicyRefuses_Denied"), [Test 2](../../backend/Platform.Access.Tests/OutcomePolicyEngineTests.cs#L144 "ACC08_Outcome_Exhaustive_AllowOnlyForPermitWithoutReason_AndDenyNeverCarriesEngineReasons"), [Test 3](../../backend/Platform.Access.Tests/OutcomePolicyEngineTests.cs#L133 "ACC08_Outcome_NullResult_DeniedAsPolicyError") |
| Anonimni subjekt i neaktivan nalog na zaštićenoj akciji se odbijaju pre politike. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | [Test 1](../../backend/Platform.Access.Tests/OutcomePolicyEngineTests.cs#L266 "ACC08_Outcome_AnonymousOnProtectedAction_PolicyIsNeverCalled"), [Test 2](../../backend/Platform.Access.Tests/OutcomePolicyEngineTests.cs#L255 "ACC08_Outcome_NonActiveAccount_PolicyIsNeverCalled") |
| Neusklađen scope ili tip resursa i neispravan identitet politike sprečavaju dozvolu. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | [Test 1](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L114 "ACC05_CourseActionWithoutResource_DeniedAsPolicyError"), [Test 2](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L124 "ACC05_NonCourseActionWithResource_DeniedAsPolicyError"), [Test 3](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L134 "ACC05_UndefinedActionScope_DeniedAsPolicyError"), [Test 4](../../backend/Platform.Access.Tests/OutcomePolicyEngineTests.cs#L279 "ACC08_Outcome_BlankPolicyIdOrVersion_DeniedAndNotCalled"), [Test 5](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L497 "ACC05_Composition_AuditActionWithoutPolicyOrCorrectResource_IsDenied") |
| Greška kataloga, registra ili politike, otkazivanje i istek evaluacije daju Deny, uključujući asinhroni kvar i politiku koja ignoriše token. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | [Test 1](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L428 "ACC05_CatalogThrows_DeniedAsPolicyError"), [Test 2](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L439 "ACC05_RegistryThrows_DeniedAsPolicyError"), [Test 3](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L356 "ACC05_PolicyFaultsAsynchronously_DeniedAsPolicyError"), [Test 4](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L378 "ACC05_CallerCancellation_DeniedNotThrown"), [Test 5](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L415 "ACC05_PolicyIgnoringCancellation_StillReturnsDenyWithinTimeout") |
| Nevažeće ili duple deklaracije se odbijaju. Strogi režim odbija nedostajuću politiku bez izuzetka i izuzetak koji ima politiku. | [`ActionCatalogValidator`](../../backend/Platform.Access/Infrastructure/Catalog/ActionCatalogValidator.cs), [Izvor](../../backend/Platform.Access/Application/Services/AccessConfigurationValidator.cs "AccessConfigurationValidator"), [Izvor](../../backend/Platform.Access/Composition/AccessServiceCollectionExtensions.cs "AccessServiceCollectionExtensions") | [Test 1](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L134 "ACC05_Composition_RejectsDuplicateActionAndPolicyRegistrations"), [Test 2](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L257 "ACC05_Catalog_RejectsInvalidResourceTypeUsingMetadataRules"), [Test 3](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L248 "ACC05_Catalog_RejectsUnknownScope"), [Test 4](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L433 "ACC05_Startup_StrictCoverageWithMissingPolicies_PreventsStart"), [Test 5](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L339 "ACC05_Validator_ExemptActionThatAlsoHasPolicy_Rejected"), [Test 6](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L329 "ACC05_Validator_ExemptionForUnknownAction_Rejected"), [Test 7](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L410 "ACC05_Startup_PolicyForUnknownAction_PreventsStart") |
| Katalog i registar se zamrzavaju. Uz uključene host DI provere, singleton politika sa scoped zavisnošću sprečava start. | [Izvor](../../backend/Platform.Access/Composition/AccessConfigurationStartupCheck.cs "AccessConfigurationStartupCheck"), [Izvor](../../backend/Platform.Access/Composition/AccessServiceCollectionExtensions.cs "AccessServiceCollectionExtensions"), [`Program`](../../backend/Platform.Api/Program.cs) | [Test 1](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L395 "ACC05_Startup_FreezesActionAndPolicyRegistration"), [Test 2](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L163 "ACC05_Composition_ScopeValidationRejectsScopedPolicyDependency") |
| Kompozicija stvarnog API-ja održava `results.sensitive.read` kao katalogizovanu akciju bez politike (`NoPolicy`) i odbija uklonjenu `evaluation.task.process` kao `UnknownAction`. | [API registracija](../../backend/Platform.Api/Program.cs) | [Provera u API hostu](../../backend/Platform.Access.Tests/ApiEndpointCoverageTests.cs#L61) |
| Ruta bez zahteva za pristup ili sa više zahteva se odbija. Grupni zahtev se primenjuje i stvarne API rute podležu proveri metadata. | [`AccessControlMiddleware`](../../backend/Platform.Access/Middleware/AccessControlMiddleware.cs) | [Test 1](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L260 "ACC05_Route_without_metadata_is_fallback_denied"), [Test 2](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L329 "ACC05_Multiple_requirements_are_denied_and_audited"), [Test 3](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L208 "ACC05_Group_level_RequireAccess_is_enforced"), [Test 4](../../backend/Platform.Access.Tests/ApiEndpointCoverageTests.cs#L20 "ACC05_Every_real_route_has_exactly_one_access_requirement") |
| Legacy javni ili delegirani marker izaziva odbijanje čak i uz prisutan `RequireAccess`. | [`AccessControlMiddleware`](../../backend/Platform.Access/Middleware/AccessControlMiddleware.cs) | [Test 1](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L70 "MiddlewareUsesAccessCompositionAndKeepsDenialsUniform") |
| Nevažeći ili predugačak ID iz route se odbija pre engine-a. Tip resursa je deklarisan u endpoint metadata. | [`AccessControlMiddleware`](../../backend/Platform.Access/Middleware/AccessControlMiddleware.cs), [`AccessMetadataRules`](../../backend/Platform.Access/Middleware/Metadata/AccessMetadataRules.cs) | [Test 1](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L363 "ACC05_Invalid_resource_id_is_denied_before_engine"), [Test 2](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L373 "ACC05_Overlong_resource_id_is_denied_before_engine"), [Test 3](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L456 "ACC05_RequireAccess_reports_invalid_registrations") |
| Kvar subject providera ili engine-a i null ili nepoznat ishod ne propuštaju zahtev do handlera. | [`AccessControlMiddleware`](../../backend/Platform.Access/Middleware/AccessControlMiddleware.cs) | [Test 1](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L409 "ACC05_Subject_provider_failure_is_denied"), [Test 2](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L391 "ACC05_Engine_exception_is_denied"), [Test 3](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L400 "ACC05_Engine_cancelled_task_is_denied_while_client_connected"), [Test 4](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L342 "ACC05_Null_decision_is_denied"), [Test 5](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L351 "ACC05_Unknown_outcome_value_is_denied") |
| HTTP odbijanje ne pokreće handler. Anonimno odbijanje dobija 401. Proveren 403 je generički i ima `no-store`. | [`AccessControlMiddleware`](../../backend/Platform.Access/Middleware/AccessControlMiddleware.cs), [`AccessProblemDetailsWriter`](../../backend/Platform.Access/Middleware/AccessProblemDetailsWriter.cs) | [Test 1](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L217 "ACC05_Deny_does_not_call_handler_and_returns_generic_403"), [Test 2](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L243 "ACC05_Anonymous_subject_gets_401") |
| Ekvivalentan javni odgovor za postojeći tuđi i nepostojeći resurs, uz izuzimanje dinamičkog correlation ID-ja. | [`AccessProblemDetailsWriter`](../../backend/Platform.Access/Middleware/AccessProblemDetailsWriter.cs) | [Test 1](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L70 "MiddlewareUsesAccessCompositionAndKeepsDenialsUniform") |

</details>

<details>
<summary><strong>ACC-08 — poreklo konteksta, vlasništvo i pravila</strong></summary>

#### ACC-08 — poreklo konteksta, vlasništvo i pravila

| Kontrola | Kod | Testovi |
|---|---|---|
| Identitet dolazi od server-side subject providera. Klijentski headeri i query parametri u testiranom zahtevu ne menjaju subjekt ili korelaciju. Sistemska uloga dolazi sa servera i greška direktorijuma ne daje admin ulogu. | [`AccessControlMiddleware`](../../backend/Platform.Access/Middleware/AccessControlMiddleware.cs), [`SystemRoleSubjectProvider`](../../backend/Platform.Api/Security/IdentityAccess/SystemRoleSubjectProvider.cs) | [Test 1](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L428 "ACC05_Client_supplied_identity_role_course_and_correlation_are_ignored"), [Test 2](../../backend/Platform.Access.Tests/SystemRoleSubjectProviderTests.cs#L43 "ACC08_RequestHeaderRole_IsIgnoredAndStatePreserved"), [Test 3](../../backend/Platform.Access.Tests/SystemRoleSubjectProviderTests.cs#L70 "ACC08_AdminDirectoryException_FailsClosedAndLogsOnlyExceptionType"), [Test 4](../../backend/Platform.Access.Tests/SystemRoleSubjectProviderTests.cs#L32 "ACC08_InvalidSubjectId_AdminRoleRemainsNone") |
| Kontekstualna politika koristi serversko vlasništvo, kurs, status i vreme i kada query parametri ili JSON telo sadrže suprotne vrednosti. | [Middleware](../../backend/Platform.Access/Middleware/AccessControlMiddleware.cs) · [Snapshot loader](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs) | [MiddlewareUsesAccessCompositionAndKeepsDenialsUniform](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L70) proverava query i poredi odbijanja. [AuthorizationIgnoresConflictingContextInJsonBody](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L279) koristi istog subjekta i telo za tuđi i sopstveni pokušaj, proverava serverski subjekt i resurs u audit zahtevu i broji handler pozive. Dokaz važi za ulaz u centralnu politiku u testnom hostu. |
| Razvojni izvori se aktiviraju samo u Development uz eksplicitni flag. Podrazumevani izvori nemaju članstvo ili opis resursa koji bi dali pristup. | [Izvor](../../backend/Platform.Access/Composition/AccessDevelopmentServiceCollectionExtensions.cs "AccessDevelopmentServiceCollectionExtensions"), [Izvor](../../backend/Platform.Access/Composition/AccessServiceCollectionExtensions.cs "AccessServiceCollectionExtensions") | [Test 1](../../backend/Platform.Access.Tests/DevelopmentSourcesTests.cs#L26 "ACC08_FlagOutsideDevelopment_RegistersNothing"), [Test 2](../../backend/Platform.Access.Tests/DevelopmentSourcesTests.cs#L39 "ACC08_DevelopmentWithoutExplicitTrue_RegistersNothing"), [Test 3](../../backend/Platform.Access.Tests/DevelopmentSourcesTests.cs#L84 "ACC08_ProductionHost_UsesEmptySourcesEvenWithFlag"), [Test 4](../../backend/Platform.Access.Tests/CourseRoleAccessPolicyTests.cs#L234 "AddAccessControl_DefaultContextReaders_DenyCourseActions") |
| Uloga se vezuje za aktivno članstvo konkretnog korisnika i kurs konkretnog resursa. Tuđe ili ukinuto članstvo ne daje dozvolu. | [`CourseRoleAccessPolicy`](../../backend/Platform.Access/Infrastructure/Policies/CourseRoleAccessPolicy.cs), [`OwnershipScopeGuard`](../../backend/Platform.Access/Infrastructure/Guards/OwnershipScopeGuard.cs) | [Test 1](../../backend/Platform.Access.Tests/CourseRoleAccessPolicyTests.cs#L138 "NonActiveMembership_IsDenied"), [Test 2](../../backend/Platform.Access.Tests/CourseRoleAccessPolicyTests.cs#L115 "MissingMembership_IsDenied"), [Test 3](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L162 "ACC08_MembershipAccountDifferentFromSubject_Denies"), [Test 4](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L171 "ACC08_RoleFromDifferentCourse_DeniesContextMismatch"), [Test 5](../../backend/Platform.Access.Tests/Snapshots/GuardPipelineTests.cs#L102 "ACC08_GuardPipeline_MembershipRevokedBetweenDecisions_DenyNext") |
| Vlasništvo i dozvoljena relacija se proveravaju tamo gde ih akcija zahteva. Student ne dobija pristup tuđem pokušaju ni unutar istog kursa. Vlasništvo samo ne zamenjuje ulogu. | [`OwnershipScopeGuard`](../../backend/Platform.Access/Infrastructure/Guards/OwnershipScopeGuard.cs), [`CourseRoleAccessPolicy`](../../backend/Platform.Access/Infrastructure/Policies/CourseRoleAccessPolicy.cs) | [Test 1](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L133 "ACC08_CourseRoleWithoutOwner_DoesNotPermitOwnershipAction"), [Test 2](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L125 "ACC08_OwnerWithoutCourseRole_DoesNotPermit"), [Test 3](../../backend/Platform.Access.Tests/DevelopmentSourcesTests.cs#L342 "ACC08_StudentReadsAttemptOfClassmateInSameCourse_Deny"), [Test 4](../../backend/Platform.Access.Tests/DevelopmentSourcesTests.cs#L354 "ACC08_StudentSubmitsAttemptOfClassmateInSameCourse_Deny"), [Test 5](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L25 "ACC08_ActionRelationMatrix_MatchesPolicyDefinition") |
| Asistent mora imati eksplicitnu delegaciju za konkretnu delegabilnu akciju. | [`CourseRoleAccessPolicy`](../../backend/Platform.Access/Infrastructure/Policies/CourseRoleAccessPolicy.cs), [`OwnershipScopeGuard`](../../backend/Platform.Access/Infrastructure/Guards/OwnershipScopeGuard.cs) | [Test 1](../../backend/Platform.Access.Tests/CourseRoleAccessPolicyTests.cs#L67 "Assistant_IsDeniedWhenActionWasNotDelegated"), [Test 2](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L115 "ACC08_AssistantDelegationForNonDelegableLabDraftManage_Denies") |
| Opis drugog resursa i članstvo drugog korisnika ili kursa se odbacuju. Grantovi za drugog nosioca ili akciju se filtriraju. | [`EvaluationSnapshotLoader`](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs) | [Test 1](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L523 "ACC08_Load_DescriptorForDifferentResource_Rejected"), [Test 2](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L531 "ACC08_Load_MembershipOfAnotherAccountOrCourse_Rejected"), [Test 3](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L543 "ACC08_Load_GrantsOfOtherHoldersOrActions_AreDropped") |
| Pri `attempt.create` i `assignment.manage` registrovani čitač koristi `CourseId` iz potvrđenog opisa dodele. Njegovo stanje ima prednost nad atributom dodele. Nedostajući kurs ili nepoznato stanje daje `Missing`, a greška čitanja daje `DependencyFailure` loader-a. Ostale akcije preskaču čitač. | [Snapshot loader](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs) · [Team21 čitač stanja kursa](../../backend/Platform.Api/Modules/Access/Integration/Team21CourseStatusAttributeReader.cs) | [Testovi vezivanja i učitavanja stanja kursa](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L111) proveravaju prosleđeni kurs i token, zamenu atributa, odsutan kurs i kvar. [Testovi Team21 adaptera](../../backend/Platform.Access.Tests/Integration/Team21CourseStatusAttributeReaderTests.cs) proveravaju mapiranje rezultata i prosleđivanje greške uz kontrolisani ACC-01 izvor. |
| G8 za `attempt.create` traži eksplicitni status kursa `Active` i odvojeno proverava da je dodela aktivna i dostupna. | [Pravila](../../backend/Platform.Access/Application/Rules/ContextualAccessRules.cs) | [Status kursa u G8](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs#L114) pokriva arhiviran, odsutan, pogrešno tipiziran i nepoznat status uz pozitivnu kontrolu. [Status i dostupnost dodele u G8](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs#L150) izoluje oba predikata dodele. |
| LAB opis u izboru bez ACC-08 seed-a koristi repozitorijum laboratorija. Loader proverava da opis odgovara traženom resursu. | [LAB resolver](../../backend/Platform.Api/Modules/Laboratories/Infrastructure/DevelopmentLaboratoryAccessAdapters.cs) · [Snapshot loader](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs) | [LaboratoryResourceAccessResolver_ResolvesDescriptorAndReturnsNullForMissingLaboratory](../../backend/Laboratories.Tests/LaboratoryResourceAccessResolverTests.cs#L16) proverava identitet resursa, kurs, vlasnika, status, atribut `LaboratoryStatus` i odsutan zapis preko in-memory repozitorijuma. Za putanju kroz konfigurisan API i skladište ostaje integraciona provera. |
| Tipizirana greška kompozicije sprečava start, a neuspešno ili nekonzistentno čitanje ne može proizvesti validan snapshot. | [Startup](../../backend/Platform.Access/Composition/AccessConfigurationStartupCheck.cs) · [Snapshot loader](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs) | [Testovi](../../backend/Platform.Access.Tests/Composition/ContextualPolicyRegistrationTests.cs "Obavezni G8 skup"), [Testovi](../../backend/Platform.Access.Tests/DevelopmentSourcesTests.cs "konflikt Development izvora"), [Testovi](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs "nepodudaranje resursa i članstva, kvarovi i otkazivanje"), [Testovi](../../backend/Platform.Access.Tests/Composition/ContextualPolicyRegistrationTests.cs "neuspešan izvor kroz stvarnu kontekstualnu politiku"). |
| Atributi, grantovi i skup delegacija kopiraju se u snapshot. Nova odluka čita ažurirane podatke i serversko vreme. | [`EvaluationSnapshotLoader`](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs), [`ContextualAccessPolicy`](../../backend/Platform.Access/Infrastructure/Policies/ContextualAccessPolicy.cs) | [Test 1](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L218 "ACC08_Load_FreezesDelegatedActionsBeforeTheDecisionUsesMembership"), [Test 2](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L571 "ACC08_Load_AttributesAreCopied_LaterSourceChangeDoesNotAffectSnapshot"), [Test 3](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L600 "ACC08_Load_SnapshotGrantListCannotBeChangedThroughTheSourceList"), [Test 4](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L159 "ACC08_Pipeline_SourceChangedBetweenDecisions_NextDecisionSeesIt"), [Test 5](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L146 "ACC08_Pipeline_ClockMovesBetweenDecisions_NextDecisionSeesIt") |
| Nedostajući resurs ili atribut, atribut pogrešnog tipa i rezultat `Unknown` kod obaveznog uslova ili zabrane ne daju permit. Greška ili timeout resolvera završava odbijanjem u engine-u. | [`ContextualAccessPolicy`](../../backend/Platform.Access/Infrastructure/Policies/ContextualAccessPolicy.cs), [`RuleSet`](../../backend/Platform.Access/Application/Rules/RuleSet.cs), [`SnapshotConditions`](../../backend/Platform.Access/Application/Rules/SnapshotConditions.cs) | [Test 1](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L175 "ACC08_Pipeline_ResourceNotFound_DeniedAsMissingAttribute"), [Test 2](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L198 "ACC08_Pipeline_MissingProhibitionAttribute_NeverAllowed"), [Test 3](../../backend/Platform.Access.Tests/Rules/SnapshotConditionTests.cs#L66 "ACC08_AttrEquals_WrongTypeInSource_IsUnknownNotFalse"), [Test 4](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L237 "ACC08_Pipeline_ResolverIgnoringCancellation_DeniedWithinPolicyTimeout"), [Test 5](../../backend/Platform.Access.Tests/Snapshots/ContextualPipelineTests.cs#L223 "ACC08_Pipeline_ResolverFaultsAsynchronously_DeniedAsPolicyError") |
| Kvar atributnog izvora nakon G6 dovodi do generičkog `403` sa `no-store`, bez poziva handlera. Odluka `PolicyError` i korelacija stižu testnom audit writer-u. | [Kontekstualna politika](../../backend/Platform.Access/Infrastructure/Policies/ContextualAccessPolicy.cs) · [Middleware](../../backend/Platform.Access/Middleware/AccessControlMiddleware.cs) | [AttributeSourceFailureReturnsGenericDenialAndAuditsSameRequest](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L231) aktivira resolver uz validno članstvo i vlasništvo i proverava uspešnu kontrolu. [AccessOperationTests](../../backend/Platform.Access.Tests/AccessOperationTests.cs) potvrđuje interni `Timeout`, `Cancelled` i `DependencyFailure`. |
| Zabrana nadjačava ispunjene uslove. Redosled pravila ne menja ishod, a dodavanje pravila ne pretvara odbijanje u permit. | [`RuleSet`](../../backend/Platform.Access/Application/Rules/RuleSet.cs), [`RuleEvaluation`](../../backend/Platform.Access/Application/Rules/RuleEvaluation.cs) | [Test 1](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L31 "ACC08_ProhibitionTrue_OverridesAllRequirements"), [Test 2](../../backend/Platform.Access.Tests/Rules/RulePropertyTests.cs#L46 "ACC08_RuleOrder_NeverChangesVerdictReasonOrRuleId"), [Test 3](../../backend/Platform.Access.Tests/Rules/RulePropertyTests.cs#L65 "ACC08_AddingAnyRule_NeverTurnsNonPermitIntoPermit") |
| Prazan skup obaveznih pravila, dupli ID-jevi ili preveliko stablo pravila se odbijaju. Uslovi i zabrane u skupu pravila i deca ugrađenih `AllOf` i `AnyOf` uslova čuvaju se u privatnim kopijama. Javni prikazi kolekcija odbijaju zamenu elemenata. | [`RuleSet`](../../backend/Platform.Access/Application/Rules/RuleSet.cs), [`RuleLimits`](../../backend/Platform.Access/Application/Rules/RuleLimits.cs) | [Test 1](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L125 "ACC08_NoRequirements_Rejected_BecauseItWouldPermitEverything"), [Test 2](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L132 "ACC08_DuplicateRuleIds_RejectedAcrossRequirementsAndProhibitions"), [Test 3](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L186 "ACC08_DepthAtLimit_AcceptedAndOneOver_Rejected"), [Test 4](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L199 "ACC08_NodeCountAtLimit_AcceptedAndOneOver_Rejected"), [Test 5](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L226 "ACC08_TooManyRules_Rejected"), [Test 6](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L255 "ACC08_CallerCannotMutateRulesAfterConstruction"), [Test 7](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L266 "ACC08_PublicRuleCollectionsRejectReplacement"), [Test 8](../../backend/Platform.Access.Tests/Rules/ConditionCombinatorTests.cs#L89 "ACC08_CombinatorPublicChildrenRejectReplacement") |
| `attempt.create` koristi serversko vreme i uključivu granicu `now <= DueAtUtc`. Eksplicitni `AllowStartAfterDeadline` dozvoljava kasni start. Izdvojeni uslov `NowBefore` zadržava strogu granicu. | [Katalog pravila](../../backend/Platform.Access/Application/Rules/ContextualAccessRules.cs) · [Vremenski uslovi](../../backend/Platform.Access/Application/Rules/SnapshotConditions.cs) | [Testovi](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs "ContextualRulesCompositionTests") |
| `AccessOperation` vraća tipizirane ishode za istek vremena, otkazivanje i kvar zavisnosti. | [AccessOperation](../../backend/Platform.Access/Application/Services/AccessOperation.cs) | [Timeout](../../backend/Platform.Access.Tests/AccessOperationTests.cs#L11) · [Otkazivanje](../../backend/Platform.Access.Tests/AccessOperationTests.cs#L27) · [Kvar zavisnosti](../../backend/Platform.Access.Tests/AccessOperationTests.cs#L41) |
| `attempt.create` zahteva status kursa `Active`. Arhiviran, odsutan, pogrešno tipiziran i nepoznat status daju Deny. Arhivirana ili nedostupna dodela takođe daje Deny. Arhiviran LAB se odbija kroz G8 proveru nearhiviranog stanja `Draft`. Vlasničko mapiranje stvarne veze dodela–revizija–LAB ostaje otvoreno. | [Pravila](../../backend/Platform.Access/Application/Rules/ContextualAccessRules.cs) | [Status kursa](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs#L114) · [Status i dostupnost dodele](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs#L150) · [Arhivirani LAB i dodela u Development-u](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L269) |
| `attempt.submit` zahteva `InProgress`. `attempt.read.course` i `attempt.review` zahtevaju `AwaitingManualReview`. Kompozicioni testovi pokrivaju dozvoljen, pogrešan i nedostajući status za sve tri akcije. | [Katalog pravila](../../backend/Platform.Access/Application/Rules/ContextualAccessRules.cs) | [Testovi](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs "ContextualRulesCompositionTests") |
| Guard može da odbije zahtev pre G8 i kada status zadovoljava G8. HTTP test prolazi proveru uloge, zatim odbija zahtev jer je članstvo u snimku suspendovano. Test tuđeg resursa proverava i odsustvo efekta handlera. | [Kontekstualna politika](../../backend/Platform.Access/Infrastructure/Policies/ContextualAccessPolicy.cs) | [Test 1](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L70 "MiddlewareUsesAccessCompositionAndKeepsDenialsUniform") |

</details>

<details>
<summary><strong>Privilegovani pristup i audit</strong></summary>

#### Privilegovani pristup i audit

| Kontrola | Kod | Testovi |
|---|---|---|
| U izolovanoj politici za `results.sensitive.read` neophodni su admin uloga i važeći grant za odgovarajućeg nosioca, akciju i scope. Opozvan, istekao, budući ili samostalno izdat grant se odbija. | [`ResultsSensitiveReadPolicy`](../../backend/Platform.Access/Infrastructure/Grants/ResultsSensitiveReadPolicy.cs), [`ElevatedGrantValidator`](../../backend/Platform.Access/Infrastructure/Grants/ElevatedGrantValidator.cs) | [Test 1](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L358 "Engine_DeniesAdministratorWithoutGrant"), [Test 2](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L238 "NonAdministratorWithValidGrant_IsDenied"), [Test 3](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L207 "AdministratorWithGrantForAnotherCourse_IsDenied"), [Test 4](../../backend/Platform.Access.Tests/Grants/ElevatedGrantValidatorTests.cs#L86 "GrantForAnotherAction_IsRejected"), [Test 5](../../backend/Platform.Access.Tests/Grants/ElevatedGrantValidatorTests.cs#L94 "GrantForAnotherResource_IsRejected"), [Test 6](../../backend/Platform.Access.Tests/Grants/ElevatedGrantValidatorTests.cs#L78 "RevokedGrant_IsRejected"), [Test 7](../../backend/Platform.Access.Tests/Grants/ElevatedGrantValidatorTests.cs#L60 "ExpiredGrant_IsRejectedExactlyAtExpiry"), [Test 8](../../backend/Platform.Access.Tests/Grants/ElevatedGrantValidatorTests.cs#L69 "GrantNotYetActive_IsRejectedUntilNotBefore"), [Test 9](../../backend/Platform.Access.Tests/Grants/ElevatedGrantValidatorTests.cs#L119 "SelfIssuedGrant_IsRejected") |
| Grant sa praznim ID-jem se odbija. Među važećim grantovima bira se opseg resursa pre opsega kursa, zatim raniji istek i manji GUID. Engine prenosi izabrani `GrantId` i provereni `CourseId` samo za permit bez razloga odbijanja. Grant za rezultate ne proširuje prava nad pokušajem. | [Grant politika](../../backend/Platform.Access/Infrastructure/Grants/ResultsSensitiveReadPolicy.cs) · [Validator](../../backend/Platform.Access/Infrastructure/Grants/ElevatedGrantValidator.cs) · [Engine](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | [Engine_DeniesAdministratorWithEmptyGrantId](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L369) zadržava druge uslove granta i proverava `Deny / NotPermitted` i null ID. [Prioritet opsega, isteka i ID-ja](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L99) proverava svaki kriterijum. [Engine_AllowCarriesGrantIdChosenByPolicy](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L347) i [Odbacivanje ID-ja pri odbijanju](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L402) proveravaju prenos pri dozvoli i odbacivanje pri nevažećem permitu ili odbijanju. [Izolacija od akcija nad pokušajem](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveGrantIsolationTests.cs) koristi ručno registrovanu Results politiku, stvarne Access politike za pokušaje i testne izvore. Pokušaji se u tom fixture-u mogu odbiti već na G6 zbog odsutnog opisa ili članstva. Za dokaz tačnog razloga posle validnog G6 potrebna je zasebna kontrola. |
| API drži `results.sensitive.read` u `ActionsWithoutPolicy`. Stvarni DI kompozicioni tok daje `Deny / NoPolicy` za tu katalogizovanu akciju i `Deny / UnknownAction` za uklonjenu `evaluation.task.process`. | [API kompozicija](../../backend/Platform.Api/Program.cs) · [Engine](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | [ACC05_CatalogActionsRemainNoPolicyInRealApiComposition](../../backend/Platform.Access.Tests/ApiEndpointCoverageTests.cs#L61) koristi centralni `IAccessDecision` iz Development API testnog hosta i proverava oba ishodna oblika. |
| Nedostupnost audita, timeout ili prekid HTTP zahteva ne pretvaraju Deny u Allow. Upis ima nezavisan token i vremensko ograničenje. | [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs), [`AccessControlMiddleware`](../../backend/Platform.Access/Middleware/AccessControlMiddleware.cs), [`CentralAccessAuditWriter`](../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs) | [Test 1](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L486 "ACC05_AuditThrows_DenyStaysDeny"), [Test 2](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L510 "ACC05_AuditTimeoutCancelsWriterOperationAndPreservesDenial"), [Test 3](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L286 "ACC05_RequestAbortedDoesNotCancelAuditBeforeIndependentTimeout"), [Test 4](../../backend/Platform.Access.Tests/Auditing/AccessAuditHostIntegrationTests.cs#L178 "PlatformApi_UnavailableAuditStillReturns403AndLogsAlarm") |
| Nevažeći ID poznatog aktera ne mapira se na anonimnog. Nevažeći opcioni detalji se izostavljaju. Korelacija dolazi iz odluke, a centralni alarm ne beleži podatke o akteru ili detalje greške. | [`AccessDeniedAuditMapper`](../../backend/Platform.Api/Security/AccessAudit/AccessDeniedAuditMapper.cs), [`CentralAccessAuditWriter`](../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs) | [Test 1](../../backend/Platform.Access.Tests/Auditing/AccessDeniedAuditMapperTests.cs#L145 "SubjectWithInvalidUserGuid_IsNotMappedToAnonymous"), [Test 2](../../backend/Platform.Access.Tests/Auditing/AccessDeniedAuditMapperTests.cs#L57 "InvalidOptionalDetails_AreOmittedSoTheDenialIsStillRecorded"), [Test 3](../../backend/Platform.Access.Tests/Auditing/AccessAuditHostIntegrationTests.cs#L109 "PlatformApi_AuditOmitsCrLfAndLogsOnlySafeFailureFields"), [Test 4](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L144 "ACC05_CorrelationId_IsSanitizedAndBoundedBeforeReturningDecision") |
| Dijagnostički trace izostavlja nevažeće identifikatore i ograničen je na 16 koraka. Vrednosti atributa i trace odluke izostavljeni su iz međumodulskog modela odluke i HTTP odbijanja. | [`DecisionTraceFormatter`](../../backend/Platform.Access/Infrastructure/Auditing/DecisionTraceFormatter.cs), [Izvor](../../backend/Platform.Access/Infrastructure/Auditing/DecisionTraceAccessAuditWriter.cs "DecisionTraceAccessAuditWriter"), [`AccessDecision`](../../backend/Platform.Access/Domain/Models/AccessDecision.cs) | [Test 1](../../backend/Platform.Access.Tests/Auditing/DecisionTraceFormatterTests.cs#L51 "UntrustedIdentifier_IsNeverWritten"), [Test 2](../../backend/Platform.Access.Tests/Auditing/DecisionTraceFormatterTests.cs#L71 "LongTrace_IsCutAtSixteenStepsAndMarkedTruncated"), [Test 3](../../backend/Platform.Access.Tests/Auditing/DecisionTraceAccessAuditWriterTests.cs#L168 "UntrustedValues_AreNeverWrittenToTheLog"), [Test 4](../../backend/Platform.Access.Tests/Rules/RuleEvaluationMappingTests.cs#L101 "ACC08_Trace_ContainsOnlyIdAndResult_NoAttributeValuesLeak"), [Test 5](../../backend/Platform.Access.Tests/OutcomePolicyEngineTests.cs#L321 "ACC08_Outcome_AccessDecisionHasNoTraceField") |
| Engine šalje trag dekoratoru za strukturisani Deny i privilegovani Allow. Testovi proveravaju razlog odbijanja, korelaciju, skraćivanje traga i nezavisan audit timeout. | [Engine](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) · [Dekorator](../../backend/Platform.Access/Infrastructure/Auditing/DecisionTraceAccessAuditWriter.cs) | [Test 1](../../backend/Platform.Access.Tests/Auditing/EngineDecisionTraceTests.cs#L97 "EngineForwardsDeniedPolicyTraceAndPreservesDenialReason") |
| Centralni audit upisuje odbijanja. Privilegovani Allow ima dijagnostički log, dok centralni Audit ugovor nema događaj za Allow. | [`CentralAccessAuditWriter`](../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs), [Izvor](../../backend/Platform.Access/Infrastructure/Auditing/DecisionTraceAccessAuditWriter.cs "DecisionTraceAccessAuditWriter") | [Test 1](../../backend/Platform.Access.Tests/Auditing/CentralAccessAuditWriterTests.cs#L116 "Allow_IsNotWritten"), [Test 2](../../backend/Platform.Access.Tests/Auditing/DecisionTraceAccessAuditWriterTests.cs#L148 "NonPrivilegedAllow_IsNotLogged"), [Test 3](../../backend/Platform.Access.Tests/Auditing/DecisionTraceAccessAuditWriterTests.cs#L158 "AllowForActionOutsideTheCatalog_IsNotLoggedAsPrivileged") |
| Izabrani `GrantId` i provereni `CourseId` dostupni su pozivaocu `IAccessDecision`. Results Audit šema je isporučena kroz #421. Dogovoreno je da servis upiše tačno jedan događaj pre vraćanja rezultata. | [AccessDecision](../../backend/Platform.Access/Domain/Models/AccessDecision.cs) · [Audit ugovor](audit/CONTRACTS.md) · [#421](https://github.com/owlCoder/security-lab/pull/421) | [Test prenosa konteksta](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L347) i [Audit testovi validatora](../../backend/Platform.Audit.Tests/AuditDraftValidatorTests.cs) pokrivaju odlučivanje i šemu. Produkcioni Results servis i trajan upis na tom toku čekaju integraciju. |
| Pojedinačni centralni upis obaveznih odbijanja u testnoj seriji i ponašanje pri nedostupnom skladištu. | [`CentralAccessAuditWriter`](../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs), [`DefaultDenyAccessDecision`](../../backend/Platform.Access/Application/Services/DefaultDenyAccessDecision.cs) | [100 odbijanja uz paralelizam 10](../../backend/Platform.Audit.Tests/AccessDenialAuditHostTests.cs#L63) proverava jedan PostgreSQL zapis po 403 i jedinstvenu korelaciju. [Red pre javnog odgovora](../../backend/Platform.Audit.Tests/AccessDenialAuditHostTests.cs#L95) proverava redosled. [50 odbijanja pri nedostupnom skladištu](../../backend/Platform.Audit.Tests/AccessDenialAuditHostTests.cs#L139) proverava 403 i jedan alarm po gubitku uz dvojnik skladišta. Produkcioni kapacitet i prekid stvarnog SQL I/O ostaju otvoreni. |

</details>

<details>
<summary><strong>Granice garancija i otvorena pokrivenost</strong></summary>

#### Granice garancija i otvorena pokrivenost

- **Registracija kontekstualnih pravila.** Izostavljen obavezni G8 skup sprečava start, a odluka bez njega daje `PolicyError` posle uspešnih G6/G7 provera. Testovi pokrivaju i namerni G7-only tok, ispravan i prazan skup. [`ContextualPolicyRegistrationTests`](../../backend/Platform.Access.Tests/Composition/ContextualPolicyRegistrationTests.cs)
- **Status laboratorije.** [LAB resolver](../../backend/Platform.Api/Modules/Laboratories/Infrastructure/DevelopmentLaboratoryAccessAdapters.cs) obezbeđuje `LaboratoryStatus` kad ACC-08 seed nije aktivan. `lab.read` ima G6/G7 bez obaveznog G8 skupa. Vlasnički PostgreSQL test studentskog prikaza odbija neobjavljenu laboratoriju. Aktivnu dodelu proverava Assignment/Attempt tok u Development kompoziciji. Zabranu upisa metapodataka arhivirane laboratorije i pripadajuće POST/PATCH testove prati [#416](https://github.com/owlCoder/security-lab/pull/416). [Katalog pravila](../../backend/Platform.Access/Application/Rules/ContextualAccessRules.cs)
- **Kurs i dodela.** [Testovi vezivanja i učitavanja stanja kursa](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L111) i [Status kursa u G8](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs#L114) potvrđuju zasebne granice loader-a i G8. Za produkcioni dokaz potrebni su `attempt.create` kroz sesiju, stvarni izvor dodele i ACC-01 stanje kursa, kao i vlasnička provera roka i atomskog limita pri upisu. Produkcioni `assignment` resolver nije registrovan. Vlasnički dokaz za atomsku rezervaciju poslednjeg pokušaja pripada ASN/ATT integraciji. Pozitivni i negativni [Development HTTP scenariji](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L269) pokrivaju odluku sa seed izvorom.
- **Produkcija i ATT.** [Production host test](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L205) proverava odsustvo probnih izvora i demo ruta čak i kada je zadat flag. [ACC-04 HTTP test](../../backend/Platform.Access.Tests/Middleware/Acc08RealAttemptHttpRouteTests.cs#L43) koristi stvarnu PUT rutu za odgovor uz testni ATT provider. Proverava isti javni 404 za tuđ i nepostojeći pokušaj, autorizovani identitet i resurs i efekte kod Allow i Deny. Stvarni ATT provider i produkciono mapiranje snapshot-a, statusa i efekata ostaju za integracioni dokaz.
- **Granica između modula.** Access veruje registrovanim server-side izvorima i eksplicitnim politikama drugih modula. Tačnost izvora, izdavanje grantova i ponovna provera pri promeni podataka između odluke i izvršenja pripadaju vlasnicima operacija. Snapshot kopira mapu atributa i listu grantova i zamrzava kopiju skupa delegacija. [`ACC08_Load_FreezesDelegatedActionsBeforeTheDecisionUsesMembership`](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L218). [ACC-04 kontrola promenjene odobrene verzije](../../backend/Platform.Coursework.Tests/ProviderIntegrationHttpTests.cs) dokazuje 404 bez čitanja odgovora uz ATT dvojnik. Atomskost upisa i istorijski rezultat nakon promene vlasništva zahtevaju dokaz u produkcionom ATT/ASN skladištu. [Učitavanje snapshot-a](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs)
- **Servisni identitet.** [ACC05_CatalogActionsRemainNoPolicyInRealApiComposition](../../backend/Platform.Access.Tests/ApiEndpointCoverageTests.cs#L61) potvrđuje da uklonjena `evaluation.task.process` daje `UnknownAction`, dok `results.sensitive.read` zadržava `NoPolicy`. [API kompozicija](../../backend/Platform.Api/Program.cs)
- **Audit i operativna ograničenja.** Testovi proveravaju sanitizaciju, timeout i očuvanje odbijanja pri kvaru. [PostgreSQL HTTP test](../../backend/Platform.Access.Tests/Auditing/AccessAuditHostIntegrationTests.cs#L218) veže korelaciju iz 403 tela na testnoj ruti za jedan `access.denied` red sa `policyId` i `policyVersion`. Zahteva `AUDIT_TEST_RUNTIME_CONNECTION_STRING`. Za stvarni ACC-04 PUT postoji zaseban test za jedan trajni 404 zapis uz testni ATT provider. Imenovani test je prošao u lokalnom Audit PostgreSQL koraku. Kapacitet produkcionog upisa i prekid stvarnog I/O ostaju za proveru. Timeout ograničava čekanje na politiku ili Audit operaciju kroz centralni engine. Ukupno čekanje middleware-a na zamenski `IAccessDecision` zavisi od saradnje tog decidera sa tokenom. [Obrada timeout-a](../../backend/Platform.Access/Application/Services/AccessOperation.cs#L65) · [Čekanje odluke](../../backend/Platform.Access/Middleware/AccessControlMiddleware.cs#L120)

</details>

</details>

<details>
<summary><strong>Model pretnji</strong></summary>

### Model pretnji

Tabela povezuje svaku pretnju sa kontrolom, testom i njegovim ograničenjem.
Prethodni odeljci navode dodatne negativne slučajeve i asercije.

| ID | Rizik i kontrola | Dokaz i ograničenje |
|---|---|---|
| T1 | Akcija bez politike se odbija | [Default Deny](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L159) proverava razlog `NoPolicy`. [ACC05_CatalogActionsRemainNoPolicyInRealApiComposition](../../backend/Platform.Access.Tests/ApiEndpointCoverageTests.cs#L61) potvrđuje `NoPolicy` za Results u API kompoziciji. |
| T2 | Endpoint bez deklaracije se odbija | [Test 1](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L260 "ACC05_Route_without_metadata_is_fallback_denied") proverava fallback odbijanje. Kombinaciju važećeg zahteva i legacy markera pokriva [Test 2](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L70 "MiddlewareUsesAccessCompositionAndKeepsDenialsUniform"). |
| T3 | Greška izvora, otkazivanje ili timeout evaluacije daju Deny | [AttributeSourceFailureReturnsGenericDenialAndAuditsSameRequest](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L231) potvrđuje HTTP odgovor, audit odluku i efekat handlera pri kvaru atributnog izvora. [AccessOperationTests](../../backend/Platform.Access.Tests/AccessOperationTests.cs) proverava tri interna ishoda. Zaustavljanje stvarnog I/O ostaje nepotvrđeno. |
| T4 | Manipulacija ID-jem akcije ne menja politiku | [Test 1](../../backend/Platform.Access.Tests/ActionIdFuzzTests.cs#L38 "ACC05_RandomActionStrings_NeverAllowedUnlessExactlyRegistered") koristi fiksni seed. [Test 2](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L79 "ACC05_InvalidOrUnknownAction_DeniedAsUnknownAction") proverava razlog odbijanja. |
| T5 | Drugi resurs ili vlasnik ne daju dozvolu | [Test 1](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L523 "ACC08_Load_DescriptorForDifferentResource_Rejected") proverava vezu opisa i zahteva. [Test 2](../../backend/Platform.Access.Tests/OwnershipScopeGuardTests.cs#L142 "ACC08_OwnershipActionWithAnotherOwner_Denies") proverava G7. Zahtev za tuđi resurs kroz Access kompoziciju pokriva [Test 3](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L70 "MiddlewareUsesAccessCompositionAndKeepsDenialsUniform"). |
| T6 | Autoritativni podaci dolaze iz hosta | [Access metadata granica](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L428) proverava klijentske vrednosti identiteta i korelacije. [MiddlewareUsesAccessCompositionAndKeepsDenialsUniform](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L70) proverava query, [AuthorizationIgnoresConflictingContextInJsonBody](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L279) JSON, a [Testovi vezivanja i učitavanja stanja kursa](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L111) poreklo stanja kursa. Obrada poslovnog DTO-a pripada vlasniku endpointa. |
| T7 | G8 koristi serverski sat i autoritativno stanje | [Granični test roka](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs#L61) proverava uključiv rok i limit. [Status kursa u G8](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs#L114) i [Status i dostupnost dodele u G8](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs#L150) potvrđuju predikate stanja. Produkcioni efektivni rok i objedinjeni tok dodele i kursa čekaju integracionu proveru. |
| T8 | Nova odluka ponovo čita izvor | [Sledeća odluka posle opoziva](../../backend/Platform.Access.Tests/Snapshots/GuardPipelineTests.cs#L102) proverava promenu članstva. [ReviewFailsWhenMembershipIsSuspendedBetweenRoleAndSnapshotChecks](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L190) pokazuje odbijanje i kad se članstvo suspenduje između G6 i G7 u istom zahtevu. |
| T9 | Snapshot ograničava promene podataka tokom odluke | [Test 1](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L571 "ACC08_Load_AttributesAreCopied_LaterSourceChangeDoesNotAffectSnapshot") proverava kopiju mape atributa. [Test 2](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L218 "ACC08_Load_FreezesDelegatedActionsBeforeTheDecisionUsesMembership") proverava stabilnost delegacija. Atomarnost odluke sa upisom zahteva proveru u vlasničkom modulu. |
| T10 | Odbijanje ne otkriva podatke o resursu | [Test 1](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L217 "ACC05_Deny_does_not_call_handler_and_returns_generic_403") proverava generički odgovor i izostanak izvršenja handlera. [Test 2](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L70 "MiddlewareUsesAccessCompositionAndKeepsDenialsUniform") poredi status, telo sa normalizovanom korelacijom, tip sadržaja i `Cache-Control: no-store`. [ACC-04 HTTP test](../../backend/Platform.Access.Tests/Middleware/Acc08RealAttemptHttpRouteTests.cs#L43) dodatno poredi 404 odgovore stvarne rute uz testni provider i proverava izostanak efekata. [Novi PostgreSQL test](../../backend/Platform.Access.Tests/Middleware/Acc08RealAttemptHttpRouteTests.cs) povezuje 404 i jedini trajni događaj odbijanja. |
| T11 | Dijagnostika filtrira nedozvoljene vrednosti | [Test 1](../../backend/Platform.Access.Tests/Auditing/AccessAuditHostIntegrationTests.cs#L109 "PlatformApi_AuditOmitsCrLfAndLogsOnlySafeFailureFields") i [Test 2](../../backend/Platform.Access.Tests/Auditing/DecisionTraceAccessAuditWriterTests.cs#L168 "UntrustedValues_AreNeverWrittenToTheLog") proveravaju konkretne izlaze. Potpuni pregled logova i istorije prema rev3 ostaje otvoren. |
| T12 | Administratorski pristup zahteva odgovarajući grant | [Engine_DeniesAdministratorWithEmptyGrantId](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L369), [Prioritet opsega, isteka i ID-ja](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L99), [Engine_AllowCarriesGrantIdChosenByPolicy](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs#L346) i [Izolacija od akcija nad pokušajem](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveGrantIsolationTests.cs) potvrđuju kontrolu granta, izbor i vezivanje ID-ja i razdvajanje akcija u testnoj kompoziciji. [ACC05_CatalogActionsRemainNoPolicyInRealApiComposition](../../backend/Platform.Access.Tests/ApiEndpointCoverageTests.cs#L61) potvrđuje da je akcija bez politike u API-ju. Trajni audit, izdavanje i opoziv u stvarnom toku ostaju otvoreni. |
| T13 | Servisni subjekt može koristiti samo predviđene akcije | [API kompozicija](../../backend/Platform.Access.Tests/ApiEndpointCoverageTests.cs#L61) potvrđuje `UnknownAction` za uklonjenu `evaluation.task.process`. AUT-04 zadržava zasebnu `lab.key.read` akciju, a [test najmanjih privilegija](../../backend/Platform.Tests/LabVisibility/EvaluatorLeastPrivilegeTests.cs) proverava da evaluatorski subjekt nema pristup drugim LAB akcijama. |
| T14 | Paralelni ugovori mogu imati različita pravila | [Test 1](../../backend/Platform.Access.Tests/ApiEndpointCoverageTests.cs#L20 "ACC05_Every_real_route_has_exactly_one_access_requirement") proverava metapodatke u testnom hostu. Obaveze izvan tog pipeline-a i usklađenost svih domenskih adaptera ostaju na vlasnicima. |
| T15 | Evaluacija i audit imaju vremenske i strukturne granice | [Test 1](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L199 "ACC08_NodeCountAtLimit_AcceptedAndOneOver_Rejected") i [Test 2](../../backend/Platform.Access.Tests/DefaultDenyEngineTests.cs#L510 "ACC05_AuditTimeoutCancelsWriterOperationAndPreservesDenial") proveravaju granicu i očuvanje odluke. Kapacitet skladišta i operativna latencija ostaju nepotvrđeni. |
| T16 | Seed izvori se ograničavaju na Development | [Izolovana Production kompozicija](../../backend/Platform.Access.Tests/DevelopmentSourcesTests.cs#L84) i [Production API sa uključenim flagom](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L205) proveravaju izostanak probnih izvora i demo ruta. [Development API](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L168) proverava izbor izvora i ruta sa oba podešavanja flaga. |
| T17 | Registar se zamrzava, javni prikazi pravila ne dozvoljavaju izmene i audit nosi verziju | [Test 1](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L395 "ACC05_Startup_FreezesActionAndPolicyRegistration") i [Test 2](../../backend/Platform.Access.Tests/Auditing/AccessDeniedAuditMapperTests.cs#L38 "Deny_BecomesAccessDeniedWithCatalogDetails") proveravaju zamrzavanje i mapiranje verzije. [Test 3](../../backend/Platform.Access.Tests/Rules/RuleSetTests.cs#L266 "ACC08_PublicRuleCollectionsRejectReplacement") i [Test 4](../../backend/Platform.Access.Tests/Rules/ConditionCombinatorTests.cs#L89 "ACC08_CombinatorPublicChildrenRejectReplacement") proveravaju da pokušaj zamene elementa ne menja ishod. [PostgreSQL dokaz ID-ja i verzije politike](../../backend/Platform.Access.Tests/Auditing/AccessAuditHostIntegrationTests.cs#L218) koristi testnu 403 rutu. Ugovor sa Timom 12 traži povećanje verzije kada se promeni ponašanje politike. Izmenjene politike za `attempt.create` i `assignment.manage` prijavljuju `v2`. [Verzija politike](../../backend/Platform.Access/Infrastructure/Policies/ContextualAccessPolicy.cs#L57) |

</details>

<details>
<summary><strong>Granice poverenja</strong></summary>

### Granice poverenja

| Granica | Podaci koji prelaze granicu | Kontrola i preostali uslov |
|---|---|---|
| GP-1 · HTTP klijent → API | Sesijski cookie i route vrednosti | Host validira sesiju na rutama koje je zahtevaju. Tip resursa i akcija dolaze iz endpoint metapodataka. Access normalizuje ID. Autoritativni subjekt potiče iz server-side providera. [Test konfliktnog klijentskog konteksta](../../backend/Platform.Access.Tests/AccessControlMiddlewareTests.cs#L428) potvrđuje izbor subjekta i korelacije. |
| GP-2 · Kompozicija hosta → Access | Definicije, politike, pravila, izuzeci i DI izvori | Validacija, zamrzavanje i jedan singleton za politiku. Host mora obezbediti potrebne G8 skupove i odgovarajuće izvore. [Startup G8 test](../../backend/Platform.Access.Tests/Composition/ContextualPolicyRegistrationTests.cs) potvrđuje odbijanje nepotpune kompozicije. |
| GP-3 · Vlasnici podataka → politika | Status dodele, LAB i ATT atributi, status kursa, članstvo, delegacije, vlasnik, grantovi i serversko vreme | Loader vezuje opis za traženi tip i ID, članstvo za subjekt i kurs, grantove za akciju i nosioca. Kada postoji čitač stanja kursa, `attempt.create` i `assignment.manage` koriste kurs iz opisa dodele. Autoritativnost i usklađenost više čitanja kursa i vlasništva zavise od adaptera i vlasničke provere pre izvršavanja. [Snapshot loader](../../backend/Platform.Access/Application/Snapshots/EvaluationSnapshotLoader.cs) |
| GP-4 · Access/API → Audit i logger | Ishod, validirani detalji politike i korelacija, identitet aktera gde je predviđen | Audit mapiranje i filtriranje, nezavisan timeout i alarm pri gubitku. Ugovor odluke može nositi `GrantId`. Postojeći Audit adapteri ga izostavljaju. Direktan kursni selektor u ranom odbijanju može biti pokušani opseg. ATT i LAB zapisi ne dobijaju kurs tim mapiranjem. Trajnost i kapacitet zavise od Audit skladišta. [Test korelisanog reda](../../backend/Platform.Access.Tests/Auditing/AccessAuditHostIntegrationTests.cs#L218) i [test nedostupnog skladišta](../../backend/Platform.Audit.Tests/AccessDenialAuditHostTests.cs#L139) pokrivaju dve različite operativne situacije. |
| GP-5 · Access → HTTP klijent | Status, generički odgovor i korelacija | Interni razlog, trag i `GrantId` ostaju izvan Access HTTP odgovora. [MiddlewareUsesAccessCompositionAndKeepsDenialsUniform](../../backend/Platform.Access.Tests/Middleware/AccessCompositionMiddlewareTests.cs#L70) poredi javni odgovor za tuđi i nepostojeći resurs posle normalizacije korelacije. |

</details>

## Tehnički dodatak

<details>
<summary><strong>Pravilo registracije akcija</strong></summary>

### Pravilo registracije akcija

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

API zahteva politiku za svaku dostupnu akciju. Eksplicitni izuzeci su
`public.catalog.read`, `system.config.manage` i `results.sensitive.read`.
Za njih engine vraća `NoPolicy`. Uklonjena `evaluation.task.process` daje
`UnknownAction`. Katalog i registar se zamrzavaju pri kompoziciji.
[API registracija](../../backend/Platform.Api/Program.cs)

Politike su singleton-i i moraju bezbedno raditi paralelno. Host adapter
obezbeđuje scoped podatke u svom scope-u. Politika ne preuzima `DbContext`
ili HTTP request scope kao direktnu zavisnost. Host uključuje
`ValidateScopes` i `ValidateOnBuild`. Identitet, uloga,
članstvo, vlasništvo i vreme dolaze iz pouzdanih serverskih izvora.
Akcija deklariše opseg i, gde je primenljivo, tip resursa. Katalog i
endpoint metadata traže isti format tipa resursa, `[a-z][a-z0-9-]{0,63}`.

<details>
<summary><strong>Audit događaji</strong></summary>

#### Audit događaji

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

</details>

</details>

<details>
<summary><strong>Osnovni katalog akcija</strong></summary>

### Osnovni katalog akcija

[Validacija kataloga](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L62) proverava da su ugrađene akcije validne, jedinstvene i prisutne. Ponašanje kursnih politika i Results izuzetka opisano je u [matrici po akciji](#izvori-i-dokazi-po-akciji).

API i drugi moduli mogu dodati akcije kroz kompoziciju.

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
| `audit.events.read` | `Course` | `course` | Ne |

</details>

<details>
<summary><strong>Preduslovi i ograničenja integracije</strong></summary>

### Preduslovi i ograničenja integracije

| Oblast | Ponašanje i obaveze integratora |
|---|---|
| Metapodaci laboratorije | Rute koriste `lab.draft.manage`. Van ACC-08 seed kompozicije `LaboratoryResourceAccessResolver` daje kurs za G6 i opis sa vlasnikom i statusom za G7. Članstvo i identitet dolaze iz hosta. G7 odbija odsutan opis čak i kad G6 ima dovoljno podataka. G8 proveru arhiviranosti za ovu akciju nema, a LAB metadata POST/PATCH trenutno proveravaju postojanje resursa i sadržaj metapodataka pre upisa. LAB handler sprovodi zabranu upisa za arhiviranu laboratoriju iz #416. [#416](https://github.com/owlCoder/security-lab/pull/416) [Deklaracija rute](../../backend/Platform.Api/Modules/Laboratories/Api/LaboratoryMetadataEndpoints.cs) · [LAB resolver](../../backend/Platform.Api/Modules/Laboratories/Infrastructure/DevelopmentLaboratoryAccessAdapters.cs) · [LaboratoryResourceAccessResolver_ResolvesDescriptorAndReturnsNullForMissingLaboratory](../../backend/Laboratories.Tests/LaboratoryResourceAccessResolverTests.cs#L16) |
| Obavezni G8 skup | Startup i evaluacija odbijaju izostanak skupa za pet deklarisanih akcija. Testovi pokrivaju kompoziciju i namerni G7-only tok. [Testovi](../../backend/Platform.Access.Tests/Composition/ContextualPolicyRegistrationTests.cs) |
| Pravila i seed | `attempt.create` i razvojni podaci koriste usklađene ključeve za dostupnost, `DueAtUtc`, broj pokušaja i status kursa. [Testovi](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs "ContextualRulesCompositionTests") koristi isporučena pravila. G8 za `attempt.create` prihvata LAB status `Draft` u trenutnom modelu `Draft/Archived`, a G8 za `assignment.manage` aktivan kurs. Stvarni lanac dodela–revizija–LAB i promene stanja pri vlasničkom upisu zahtevaju zasebne dokaze. [Development HTTP](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L269) |
| Autoritativni status kursa | API izvan Development-a registruje singleton `Team21CourseStatusAttributeReader`. On otvara DI scope i koristi ACC-01 `ICourseStateReader` za `Active`, `Archived` ili odsutno stanje. Loader koristi čitač za `attempt.create` i `assignment.manage` i prepisuje postojeći atribut dodele. Bez registracije vrednost ostaje iz atributnog resolvera, uključujući razvojni seed. [Team21 čitač stanja kursa](../../backend/Platform.Api/Modules/Access/Integration/Team21CourseStatusAttributeReader.cs) · [Testovi vezivanja i učitavanja stanja kursa](../../backend/Platform.Access.Tests/Snapshots/EvaluationSnapshotLoaderTests.cs#L111) · [Testovi Team21 adaptera](../../backend/Platform.Access.Tests/Integration/Team21CourseStatusAttributeReaderTests.cs) |
| Development izvori | [LaboratoriesModule](../../backend/Platform.Api/Modules/Laboratories/LaboratoriesModule.cs) preskače svoje razvojne čitače kada je flag uključen, pa [ACC-08 kompozicija](../../backend/Platform.Access/Composition/AccessDevelopmentServiceCollectionExtensions.cs) registruje probne izvore. [Test 1](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L168 "ACC08_DemoHost_SelectsSourcesAndRoutesForFlag") prosleđuje flag kao host podešavanje pre registracije i proverava odabrane tipove čitača i dostupnost demo ruta za `true` i `false`. Odvojeni HTTP test koristi zamenjene izvore za proveru Allow/Deny ishoda. Direktan resolver test i Development HTTP par proveravaju isti resurs za dva studenta istog kursa, uključujući G8 razlog i izolaciju brojača. Imenovani HTTP testovi su prošli u dostavljenom lokalnom CI-ju. Živi demo i dokaz završnog SHA još čekaju. [Test studentskih činjenica](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L269) |
| Osetljivi rezultati | API drži `results.sensitive.read` u `ActionsWithoutPolicy` i daje `Deny / NoPolicy`. Izolovana politika prenosi izabrani `GrantId` i provereni `CourseId`. Šema v1 iz #421 prihvata samo `Success`, potvrđenog `User` aktera, kurs, `Attempt` UUID i detalje `grantId`, `policyId` i `policyVersion`. Results servis treba da pozove `DecideAsync`, upiše jedan događaj preko `ITrustedAuditWriter` i vrati podatke tek posle `Recorded`. Pri aktivaciji, timeout ili greška upisa za aktivni zahtev treba da daju 503 bez rezultata i bezbedan alarm. Predviđeni podrazumevani rok je 1 s. Potvrda vlasnika Results servisa, autoritativnog ATT opisa i produkcionog izvora grantova je otvorena. [Audit ugovor](audit/CONTRACTS.md) · [#307](https://github.com/owlCoder/security-lab/issues/307) · [#421](https://github.com/owlCoder/security-lab/pull/421) · [Stanje API-ja](../../backend/Platform.Access.Tests/ApiEndpointCoverageTests.cs#L61) |
| Prenos traga u audit | [Testovi](../../backend/Platform.Access.Tests/Auditing/EngineDecisionTraceTests.cs "EngineDecisionTraceTests") proveravaju prenos iz engine-a kroz dekorator za Deny i privilegovani Allow, korelaciju, ograničenje traga i otkazivanje. Dijagnostički Allow ostaje u dekoratoru, a trajni Results zapis pripada Results servisu. Tim 12 koristi postojeća `policyId` i `policyVersion` u Audit zapisu. Revizija deployment-a pripada operativnom logu. |
| Snapshot i rad adaptera | Loader pravi nepromenljivu kopiju delegacija. [Testovi](../../backend/Platform.Access.Tests/Composition/AccessCompositionMeasurementsTests.cs "AccessCompositionMeasurementsTests") sa testnim adapterima proveravaju dva čitanja članstva, po jedno čitanje kursa, vlasništva i atributa i nula poziva izvora grantova za običnu G8 akciju. Poseban test potvrđuje signal otkazivanja čitaču atributa. Produkciona latencija, konzistentnost između čitanja i kapacitet skladišta ostaju za operativnu proveru. |

</details>

<details>
<summary><strong>Izvori i dokazi po akciji</strong></summary>

### Izvori i dokazi po akciji

G6 koristi `IMembershipReader` i `IResourceDescriptorResolver`, sa proverom
vlasnika gde je potrebna. G7 koristi opis iz `IResourceAttributeResolver`
za tip resursa akcije, a G8 koristi obavezne atribute za konkretnu akciju.

| Okruženje | Članstvo i izvori resursa |
|---|---|
| Development, flag uključen | ACC-08 registruje probno članstvo i opise, vlasništvo i atribute za `laboratory`, `assignment` i `attempt`. Aktivne su ACC-08 demo rute. [Izbor izvora i ruta](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L171) pokriva oba stanja flaga. Puna seed kompozicija i već registrovani atributni resolveri su međusobno isključivi, uključujući uključen ACC-04 koji registruje ATT resolver. |
| Development, flag isključen | LAB most daje razvojno članstvo. `LaboratoryResourceAccessResolver` čita LAB repozitorijum za opis, kurs, vlasnika u opisu i status laboratorije. Host koristi PostgreSQL kada je zadata `Authoring` veza, inače in-memory LAB repozitorijum. ATT atributni i legacy opisni resolveri se dodaju samo uz omogućen ACC-04. ACC-08 demo rute su isključene. [Izbor izvora i ruta](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L171) proverava ovu kompoziciju. |
| Izvan Development-a, uključujući Production sa zadatim flagom | ACC-02 registruje `StoreMembershipReader`, koji za aktivnog asistenta čita važeće delegacije po kursu i serverskom vremenu. `Unavailable` ili `Failed` iz skladišta daju odbijanje i bezbedan log čitača. LAB koristi PostgreSQL uz `Authoring` vezu i nedostupni repozitorijum kada veza izostane. ATT koristi `HttpAttemptStore` samo uz konfigurisan i omogućen ACC-04. `Team21CourseStatusAttributeReader` čita stanje kursa za `attempt.create` i `assignment.manage`. Nema registrovanog Access izvora za `assignment`. Razvojni seed i ACC-08 demo rute su isključeni. [Production sa Development flagom](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L208) potvrđuje izolaciju. |

Kada je ACC-04 uključen, `AttemptResourceResolver` obavija opisni resolver
za G6. Čitanja kursa i vlasnika pokušaja dolaze iz ATT izvora, a preostali
tipovi idu prethodnom resolveru. Za akcije sa proverom vlasništva G6 traži da
registrovani `IResourceDescriptorResolver` takođe implementira
`IResourceOwnershipResolver`. ATT atributni resolver za G7/G8 prenosi kurs, vlasnika, stanje
i verziju pokušaja. API koristi prazan izvor grantova iz Access fallback-a.
[Development registracija](../../backend/Platform.Access/Composition/AccessDevelopmentServiceCollectionExtensions.cs) · [LAB modul](../../backend/Platform.Api/Modules/Laboratories/LaboratoriesModule.cs#L30) · [Članstvo](../../backend/Platform.Membership/Composition/MembershipServiceCollectionExtensions.cs) · [ATT kompozicija](../../backend/Platform.Api/Modules/Access/Api/AttemptEndpoints.cs) · [ATT atributni resolver](../../backend/Platform.Api/Modules/Access/Integration/AttemptResourceAttributeResolver.cs) · [Team21 čitač stanja kursa](../../backend/Platform.Api/Modules/Access/Integration/Team21CourseStatusAttributeReader.cs)

U tabeli **demo HTTP** označava imenovani test
[`ACC08_DemoRoutes_UseCentralAuthorizationWithIsolatedTestSources`](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs#L337).
On koristi pravi HTTP pipeline sa zamenjenim izvorima. **Kompozicija** označava
[`ContextualRulesCompositionTests`](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs)
sa kontrolisanim podacima. Status lokalne provere i granice dokaza navedeni su u [statusu izvršavanja](#izvršavanje-i-status-dokaza).

| Akcija | Provera i stvarni izvor | Dokaz |
|---|---|---|
| `lab.read` | G6/G7 za članstvo i kurs. Stvarni studentski `GET /api/labs/{id}/student-view` koristi `StudentViewPolicy` za objavljenu laboratoriju i članstvo. Prikaz vraća javna polja. AUT predlaže proveru aktivne dodele u Assignment/Attempt toku. ASN potvrđuje vlasničku rutu i stvarni dokaz. | [Demo HTTP](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs) pokriva centralnu dozvolu studentu i odbijanje nastavnika drugog kursa. `StudentView_OverPostgres_ReturnsLabWithoutAnswer`, `StudentView_OverPostgres_DraftIsNotFound` i `EnrolledStudent_GetsOnlyPublicFields` pokrivaju sadržaj i odbijanje nacrta. [PostgreSQL HTTP](../../backend/Platform.Tests/LabVisibility/LabVisibilityPostgresHttpTests.cs) · [Projekcija](../../backend/Platform.Tests/LabVisibility/StudentLabViewTests.cs) · [Dogovor sa AUT-om](https://github.com/owlCoder/security-lab/issues/307#issuecomment-7395729546) |
| `lab.draft.manage` | LAB metadata POST/PATCH koriste G6/G7 i `LaboratoryResourceAccessResolver`. Zabranu upisa arhivirane laboratorije sprovodi LAB handler. | Stvarni POST uz ACC-02 čitač nad testnim skladištima pokriva dozvolu, pogrešan kurs, odsutan resurs, nedostupno članstvo i autentifikovan nalog bez članstva. Negativni slučajevi proveravaju da nema upisa. POST i PATCH imaju zaseban LAB test za arhiviranu laboratoriju. [Access HTTP](../../backend/Platform.Access.Tests/Acc08LaboratoryMetadataAccessContextTests.cs) · [#416](https://github.com/owlCoder/security-lab/pull/416) |
| `lab.revision.publish` | Development demo akcija. Stvarni tok `POST /api/revisions/{id}/approve` koristi eksplicitni REV grant za akciju i kurs i sačuvanu politiku kursa. `ReviewService` proverava stanje, verziju, hash i validnost. Izmena i Audit potvrđuju se u istoj transakciji uz `Recorded`. | Demo HTTP ima Allow i Deny za probne uloge. `RevisionHttpWorkflowTests` pokriva objavu, nezavisnost autora i pregledavača po politici, opozvani grant i rollback pri neuspehu Audita. [Vlasnički HTTP testovi](../../backend/Platform.Laboratories.IntegrationTests/RevisionHttpWorkflowTests.cs#L121) · [Potvrda REV-05](https://github.com/owlCoder/security-lab/issues/307#issuecomment-7380768182) |
| `lab.criteria.hidden.read` | G6/G7 za nastavnika kursa. Vlasnička ruta i izvor skrivenih kriterijuma čekaju potvrdu LAB/Revision tima. | [Demo HTTP](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs) potvrđuje dozvolu nastavniku i odbijanje studenta sa probnim podacima. [Studentska projekcija](../../backend/Platform.Tests/LabVisibility/StudentLabViewTests.cs) pokriva skrivanje odgovora u zasebnom toku. Produkcioni test za čitanje kriterijuma zavisi od vlasničke rute. |
| `assignment.manage` | G6/G7 traže nastavnika kursa, a G8 aktivan kurs. Produkcioni čitač stanja kursa je Team 21. ASN-05 listing koristi `assignment.list.visible`. Vlasnička ruta za upravljanje i autoritativan izvor dodele ostaju zadatak ASN-a. | Development `PUT /api/acc08-demo/{persona}/assignments/{id}/manage` potvrđuje dozvolu nastavniku u aktivnom kursu i odbijanje kada je kurs arhiviran ili je akter student. [Demo HTTP](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs) · [ASN-05 ruta](../../backend/Platform.Api/Modules/Assignments/AssignmentsModule.cs) |
| `assignment.read.own` | G6/G7 traže aktivnog studenta vezanog za konkretnu dodelu. Development čitač daje probnu vezu dodela–student. Produkciono mapiranje vlasništva ostaje zadatak ASN-a. | Development `GET /api/acc08-demo/{persona}/assignments/{id}/own` pokriva sopstvenu i tuđu dodelu. ASN-05 `GET /api/assignments/{id}` koristi ugovor vidljivosti dodele i sopstvene kontrole upisa i grupe. [Demo HTTP](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs) · [ASN-05 HTTP](../../backend/Platform.Tests/Assignments/AssignmentsHttpTests.cs) |
| `attempt.create` | G6/G7 traže aktivnog studenta kursa. G8 proverava aktivnu i dostupnu dodelu, efektivni rok sa eksplicitnim izuzetkom za kasni start, ispravan broj preostalih pokušaja, aktivan kurs i stanje laboratorije `Draft` kao trenutno stanje životnog ciklusa za nearhiviranu laboratoriju. Upis ostaje vlasnička ASN/ATT operacija. | Development `POST /api/acc08-demo/{persona}/attempts/create/{id}` pokriva produženje za konkretnog studenta, dozvoljeni kasni start i odbijanje na limitu, za arhiviranu dodelu ili laboratoriju i za nedostupan brojač. Kompozicioni testovi proveravaju vreme pre roka, na roku i posle roka i odvojene statuse dodele i kursa. Produkcioni test sa stvarnim ASN/ATT čitačem, individualnim rokom pri upisu i konkurentnim limitom čeka vlasničku integraciju. [Demo HTTP](../../backend/Platform.Access.Tests/Acc08DevelopmentEndpointTests.cs) · [G8 testovi](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs) · [ASN ugovor](https://github.com/owlCoder/security-lab/pull/359) |
| `attempt.read` | G6/G7 za aktivnog studenta vlasnika. Uslovni ACC-04 GET koristi ATT izvor za oba sloja i dodatnu proveru u vlasničkoj operaciji. | Demo HTTP proverava dozvolu vlasniku i odbijanje drugog kursa i bivšeg člana. Coursework testovi pokrivaju vlasničko čitanje i odbijanje pri promeni vlasnika pre prenosa odgovora. [ACC-04 HTTP testovi](../../backend/Platform.Coursework.Tests/ProviderIntegrationHttpTests.cs#L271) [Test 1](../../backend/Platform.Access.Tests/DevelopmentAttributeResolverTests.cs#L224 "ACC08_Guard_StudentReadsAttemptOfClassmateInSameCourse_Deny") proverava i tuđ pokušaj u istom kursu. |
| `attempt.submit` | G6/G7 za vlasnika, G8 za `InProgress`. Izvor statusa i eventualnog isteka i provera pri upisu pripadaju dogovoru sa Attempts. | Kompozicija proverava Allow za `InProgress` i Deny za pogrešan ili nedostajući status. Demo prikazuje odluke za predaju istog vlasnika u `InProgress` i `Submitted`. Vlasnička ATT provera upisa je otvorena. [Test 1](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs#L188 "ACC08_ComposedAttemptSubmit_RequiresInProgressAttempt") · [Test 2](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs#L243 "ACC08_ComposedSubmitCourseReadAndReview_DenyWhenStatusIsMissing") |
| `attempt.read.course` | G6/G7 prihvataju nastavnika ili asistenta sa delegacijom za kurs i akciju. G8 traži `AwaitingManualReview`. Stvarni `GET /api/resource-attempts/{id}/review` dodatno zahteva nastavnika u ACC-04 i isti odobreni snapshot. | HTTP test stvarne rute uz ATT dvojnik vraća 200 nastavniku svog kursa, 404 delegiranom asistentu i proverava da odbijanje nema dodatno čitanje ili upis. Coursework fixture proverava status i odbijanje pri promeni odobrene verzije. [ACC-04 HTTP](../../backend/Platform.Access.Tests/Middleware/Acc08RealAttemptHttpRouteTests.cs) · [Coursework HTTP](../../backend/Platform.Coursework.Tests/ProviderIntegrationHttpTests.cs) · [Potvrda Tima 8](https://github.com/owlCoder/security-lab/issues/307#issuecomment-7395734499) |
| `attempt.review` | Development `GET /api/acc08-demo/{persona}/attempts/{id}/review`. G6/G7 traže nastavnika ili tačnu delegaciju asistenta za kurs, a G8 `AwaitingManualReview`. Produkciono ocenjivanje čeka ATT vlasnika. | Kompozicija pokriva ispravan, pogrešan i nedostajući status. ACC-07 testovi pokrivaju opseg akcije i kursa. Stvarna AUD-06 ruta dokazuje da opoziv ili istek delegacije važi na sledećem zahtevu iz iste sesije. [G8](../../backend/Platform.Access.Tests/Composition/ContextualRulesCompositionTests.cs) · [ACC-07 Access](../../backend/Platform.Membership.Tests/Delegations/DelegatedAccessTests.cs) · [AUD-06 HTTP](../../backend/Platform.Membership.Tests/Delegations/DelegatedAuditReadHttpTests.cs) |
| `results.sensitive.read` | Produkcioni API izuzima akciju iz registracije politike. Izolovana politika traži aktivnog administratora, opis pokušaja i važeći grant. Produkciona aktivacija čeka vlasnike Results servisa, izvora grantova i veze `AttemptId → CourseId`. Pri aktivaciji Results servis treba da upiše jedan `results.sensitive.accessed` iz iste odluke i vrati podatke tek posle `Recorded`. | Production host test dokazuje `Deny / NoPolicy` čak i sa postavljenim dublom za važeći grant. Izolovani testovi pokrivaju dozvolu, odbijanja, izbor granta i izolaciju od `attempt.*` akcija. Audit validator prihvata validan UUID pokušaja i odbija prazan ili neispravan. [Production](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadProductionHostTests.cs) · [Grantovi](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveReadPolicyTests.cs) · [Izolacija](../../backend/Platform.Access.Tests/Grants/ResultsSensitiveGrantIsolationTests.cs) · [Audit validator](../../backend/Platform.Audit.Tests/AuditDraftValidatorTests.cs) · [Audit ugovor](audit/CONTRACTS.md) |

Budući ASN adapter mapira potvrđene `IAssignmentFactsReader` i
`IAttemptCounter` iz [#359](https://github.com/owlCoder/security-lab/pull/359)
na postojeće Access portove. Development dvojnik trenutno koristi
`IResourceAttributeResolver` direktno. Za G6 host obezbeđuje autoritativni
kurs i vlasnika. Trenutna G6 kompozicija za vlasničke akcije traži da
opisni adapter podrži i `IResourceOwnershipResolver`.

Stvarni tok zavisi od šeme i skladišta iz
[#175](https://github.com/owlCoder/security-lab/pull/175), pouzdanog kursa,
veze sa studentom, statusa i veze dodela–revizija–LAB. Vlasnička operacija
pri upisu primenjuje isti efektivni rok, atomski proverava limit i čuva
uslove započetog pokušaja. Rok predaje treba potvrditi sa ASN/ATT
vlasnicima. [Dogovor o izvorima](https://github.com/owlCoder/security-lab/issues/236)

Stvarna AUD-06 ruta `GET /api/courses/{courseId}/audit-events` koristi
`audit.events.read`. PostgreSQL fixture proverava pristup nastavnika, 403
za korisnika bez članstva, 401 za nedostajuću ili nevalidnu sesiju i
važenje delegacije asistenta do isteka ili opoziva. [AUD-06 HTTP](../../backend/Platform.Membership.Tests/Delegations/DelegatedAuditReadHttpTests.cs)

</details>
<details>
<summary><strong>Implementacioni detalji</strong></summary>

### Implementacioni detalji

Očekivane greške se vraćaju kroz `AccessResult` ili odgovarajući tipizirani
ishod. Nedostajući osnovni izvor subjekta sprečava pokretanje API-ja uz
tipiziranu konfiguracionu grešku. Greške zavisnosti obrađuju se na granici poziva. Otkazivanje zahteva
i interni istek vremena imaju odvojene ishode.

API validira registraciju politika, vremenske granice i endpoint metapodatke
pre pokretanja. Kod neuspešne konfiguracije Generic Host u fazi
`StartingAsync()` dobija neuspešan zadatak sa
`AccessConfigurationException`, pre pokretanja servisa. To je granica
na kojoj host zahteva izuzetak za neuspešan start.
[Startup provera](../../backend/Platform.Access/Composition/AccessConfigurationStartupCheck.cs) · [Test validacije](../../backend/Platform.Access.Tests/ConfigurationValidationTests.cs#L433)

Tokom obrade ACC-04 zahteva, `AttemptService` poziva centralnu autorizaciju
pre čitanja odgovora ili izmene nacrta. Ugovor `IAccessDecision` vraća odluku,
a registrovana implementacija može baciti izuzetak pri pozivu ili tokom
čekanja na rezultat. Zato `CourseworkDependency.ReadAsync` na granici poziva
koristi `Result.Try` da takav kvar pretvori u neuspešan `Result<T>`.
Upozorenje beleži samo operaciju, tip greške i korelaciju.
[Ugovor odluke](../../backend/Platform.Access/Contracts/IAccessDecision.cs) · [Adapter zavisnosti](../../backend/Platform.Api/Modules/Access/CourseworkDependency.cs)

Ako je token zahteva otkazan kad se poziv završi, `AttemptService` beleži
`REQUEST_CANCELLED`, čak i ako je autorizacija vratila `Allow`. Ako token
zahteva ostane aktivan, neuspešan rezultat, izostanak odluke i `PolicyError`
daju `DECISION_UNAVAILABLE`. To obuhvata i otkazivanje same zavisnosti dok
je zahtev aktivan. Redovno odbijanje daje `ACCESS_DENIED`. U tim
slučajevima servis prekida obradu pre čitanja odgovora ili izmene nacrta i
vraća `OperationResult` sa statusom `404` i praznom vrednošću. HTTP ruta
mapira status u generički `404 RESOURCE_UNAVAILABLE`. Interni razlog ostaje
u dijagnostičkom auditu. Ako je klijent već prekinuo vezu, odgovor možda
neće biti isporučen.
[Servis](../../backend/Platform.Api/Modules/Access/AttemptService.cs) · [HTTP mapiranje](../../backend/Platform.Api/Modules/Access/Api/AttemptEndpoints.cs) · [Testovi granice autorizacije](../../backend/Platform.Access.Tests/AttemptServiceAuthorizationTests.cs)

Access koristi serverski identitet, proverava stanje naloga i odbija rute
bez jednoznačne deklaracije pristupa. Legacy marker ne daje dozvolu.
Minimalni hostovi mogu koristiti prazne izvore koji odbijaju zaštićeni
pristup i lokalni audit logger. Produkcioni host povezuje vlasničke izvore
i Audit skladište. [API kompozicija](../../backend/Platform.Api/Program.cs)

Centralni Audit koristi korelaciju iz `AccessDecision`. Samo odsutan subjekt
se mapira na `Anonymous`. Nevažeći ID prisutnog subjekta sprečava upis i
aktivira `access.audit.lost`. Nevalidno opciono polje se izostavlja. Verzija
politike može imati do tri numeričke komponente (`v1`, `v1.2`, `v1.2.3`).
Alarm beleži tip događaja, status i korelaciju. Audit upis ima nezavisan rok
i može se završiti nakon što klijent prekine zahtev. Trajnost potvrđuje
zapis u skladištu.
[Audit mapiranje](../../backend/Platform.Api/Security/AccessAudit/AccessDeniedAuditMapper.cs) · [Centralni adapter](../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs)

</details>


## Dijagrami toka podataka

<details>
<summary><strong>Konfiguracioni podaci</strong></summary>

#### Konfiguracioni podaci

```mermaid
flowchart TB
  subgraph HOST["Host i moduli"]
    DEFS["AccessActions i dodatne ActionDefinition"]
    POLICIES["CourseRolePolicies i dodatne politike"]
    RULES["AddDefaultContextualRules / AddContextualRules"]
    OPTIONS["AccessConfigurationOptions · izuzeci ostaju bez politike, uključujući Results"]
    ADAPTERS["Registrovani server-side adapteri"]
  end
  subgraph ACCESS["Platform.Access"]
    CATALOG["Validiran i zamrznut katalog"]
    REG["Zamrznut registar sa G6/G7 i G8 po akciji"]
    LOADER["Snapshot loader i mapa resolvera po tipu"]
    CHECK["Startup validacija politika i obaveznih G8 skupova"]
    READY["Kompozicija spremna"]
    ERROR["Tipizirana greška<br/>API se ne pokreće"]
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
isti tip. Startup validira pokrivenost politikama, izuzetke i prisustvo
obaveznih G8 skupova. Dostupnost autoritativnih podataka i dalje zavisi od hosta.
[Kompozicija](../../backend/Platform.Access/Composition/AccessServiceCollectionExtensions.cs) · [Startup provera](../../backend/Platform.Access/Composition/AccessConfigurationStartupCheck.cs)

</details>

<details>
<summary><strong>HTTP zahtev i AccessRequest</strong></summary>

#### HTTP zahtev i AccessRequest

```mermaid
flowchart TB
  CLIENT["HTTP klijent"] -->|"GP-1 · zahtev, selektor i cookie"| ROUTE["Rutiranje, korelacija i ranije provere hosta"]
  ROUTE -->|"Raniji odgovor"| RESPONSE["Javni HTTP odgovor"]
  ROUTE --> META["Access metapodaci odabrane rute"]
  META -->|"Nema odabrane rute"| NEXT["Nastavak pipeline-a"]
  META -->|"Neispravna deklaracija ili legacy marker"| EARLY["Rano Access odbijanje"]
  META --> SUBJECT["Serverski izvor subjekta"]
  SUBJECT --> SESSION["Validirana sesija i stanje naloga"]
  SUBJECT -->|"Samo označena Development ruta"| DEMO["Zatvoren skup probnih persona"]
  SESSION --> REQUEST["AccessRequest · akcija, resurs, subjekt i korelacija"]
  DEMO --> REQUEST
  SUBJECT -->|"Greška providera"| EARLY
  REQUEST --> DECISION["G6 · snapshot · G7 · primenljivi G8"]
  SOURCES["ACC-02/07 · Team 21 · LAB · uslovni ATT"] -->|"GP-3 · pouzdani kontekst"| DECISION
  SEED["Development seed · ASN produkcioni adapter nedostaje"] -.->|"Probni kontekst"| DECISION
  DECISION -->|"Deny"| DENY["Generičko odbijanje i primenljivo 404 mapiranje"]
  EARLY --> DENY
  DENY -->|"GP-5 · generički status i korelacija"| RESPONSE
  DECISION -->|"Allow"| OWNER["Vlasnička operacija i ponovna provera gde je primenljiva"]
  OWNER -->|"GP-5 · odgovor vlasničke operacije"| RESPONSE
```

Klijentski ID je selektor resursa. Tip i akcija dolaze iz rute. Host bira
pouzdani izvor identiteta za tu rutu. U ACC-04, vlasnička provera može da
odbije zahtev i posle centralnog `Allow`. Kompozicija politika i adaptera
prelazi GP-2 pri pokretanju hosta. GP-4 pokriva pokušaj upisa audita i
prikazan je u sledećem toku. Interni razlog, trag i `GrantId` ostaju van GP-5.
[API kompozicija](../../backend/Platform.Api/Program.cs) · [ACC-04 review test](../../backend/Platform.Access.Tests/Middleware/Acc08RealAttemptHttpRouteTests.cs#L111)

</details>

<details>
<summary><strong>Audit podaci</strong></summary>

#### Audit podaci

```mermaid
flowchart TB
  ENGINE["Decision engine"] -->|"AccessRequest + AccessDecision + opcioni interni trag"| WRITER["IAccessAuditWriter"]
  EARLY["Rano middleware odbijanje"] -->|"AccessRequest + Deny"| WRITER
  WRITER -->|"API host"| DECOR["DecisionTraceAccessAuditWriter"]
  WRITER -->|"Minimalni host"| FALLBACK["LoggerAccessAuditWriter"]
  DECOR -->|"Trag odbijanja i privilegovani Allow"| LOG["Host logger"]
  DECOR -->|"Prosleđuje svaki ishod"| CENTRAL["CentralAccessAuditWriter"]
  CENTRAL -->|"Deny"| MAPPER["AccessDeniedAuditMapper"]
  CENTRAL -->|"Allow"| DONE["Bez centralnog Access događaja"]
  MAPPER -->|"GP-4 · validirani detalji i kontekst aktera"| TRUSTED["ITrustedAuditWriter"]
  TRUSTED -->|"Recorded"| STORE["Potvrđen zapis u Audit skladištu"]
  TRUSTED -->|"Zapis nedostupan ili odbijen"| ALARM["access.audit.lost"]
  WRITER -->|"Izuzetak ili timeout upisa, odluka ostaje ista"| ALARM
  FALLBACK -->|"Deny"| LOG
  ALARM --> LOG
```

Centralni Audit čuva potvrđeno odbijanje. Logger daje dijagnostički
trag i signal pri neuspelom zapisu. Pri budućoj aktivaciji Results
vlasnički servis treba da potvrdi zaseban trajan zapis pre vraćanja podataka.
[Registracija adaptera](../../backend/Platform.Api/Security/AccessAudit/AccessAuditRegistration.cs) · [Trace dekorator](../../backend/Platform.Access/Infrastructure/Auditing/DecisionTraceAccessAuditWriter.cs) · [Centralni upis](../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs)

</details>
