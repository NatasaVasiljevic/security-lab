# Project component: IDN-05, ograničenje broja pokušaja (rate limiting po IP adresi)

**Team:** Tim 4

**Student:** Nemanja Vuksa / PR12/2023

**Specification requirements:** IDN-05 (J): „Prekomerni neuspešni pokušaji aktiviraju usporavanje/blokadu.“

Usklađeno sa (ne implementira ih ova celina, već ih poštuje ili se na njih oslanja): SEC-04, ADM-04,
AUD-01, AUD-03, AUD-04, US-15 (CSRF), ACC-05; zavisi od IDN-02 (prijava), IDN-06 (MFA) i IDN-04 (reset lozinke).

IDN-05 u timu ima tri dela. Ovaj dokument opisuje **ograničenje po IP adresi** (Nemanja Vuksa).
Ostala dva su posebno dokumentovana:

| Deo IDN-05 | Autor | Dokument |
| --- | --- | --- |
| Ograničenje broja zahteva po IP adresi (login, MFA kod, reset lozinke, promena statusa naloga) | Nemanja Vuksa | ovaj dokument |
| Privremena blokada naloga posle uzastopnih neuspeha | Milan Milošev | [`IDN-05-lockout.md`](IDN-05-lockout.md) |
| Ručno otključavanje naloga | Milan Milošev | [`IDN-05-admin-unlock.md`](IDN-05-admin-unlock.md) |
| Trajni audit odbijene prijave (#204) | Luka Kukić | [`IDN-05-throttled-audit.md`](IDN-05-throttled-audit.md) |

## Responsibilities and boundaries

- **Processes and user scenarios:**
  - Ograničenje broja zahteva po IP adresi klijenta za prijavu, unos MFA koda, reset lozinke i
    promenu statusa naloga, pre nego što zahtev stigne do provere lozinke ili koda.
  - Prekoračenje vraća `429 Too Many Requests` sa `Retry-After` (sekunde), `X-Correlation-ID`,
    `Cache-Control: no-store` i generičkim telom `{ "code": "rate_limited", ... }`, isto za
    postojeći i nepostojeći nalog.
  - Ključ brojača je IP adresa konekcije; IPv6 adrese se grupišu po /64. `X-Forwarded-For` koji
    pošalje klijent se ignoriše. Header se prihvata samo od adresa navedenih u `KnownProxies` /
    `KnownNetworks`, a te liste su podrazumevano prazne.
  - Odbijena prijava ili MFA kod ostavlja trajni audit zapis (`auth.login.throttled`,
    `auth.mfa.throttled`) kroz Audit ugovor (AUD-01).
  - Pragovi se zadaju kroz konfiguraciju/okruženje (ADM-04) i proveravaju pri startu.
- **Contracts with other modules:**
  - Imenovane politike u `RateLimitPolicies`; vlasnik endpointa samo doda atribut:

    | Politika | Endpoint | Vlasnik endpointa | Podrazumevano |
    | --- | --- | --- | --- |
    | `Login` | `POST /api/auth/login` | IDN-02 | 30 / 60 s |
    | `MfaVerify` | `POST /api/auth/mfa/verify`, `/mfa/enroll/confirm`, `/mfa/enroll/required/confirm` | IDN-06 | 20 / 300 s, jedan brojač za sve tri rute |
    | `AccountStatusChange` | `PUT /api/admin/accounts/{id}/status` | IDN-03 | 20 / 60 s |
    | `PasswordReset` | endpoint za reset lozinke | IDN-04 | 10 / 900 s |

    Kontroler: `[EnableRateLimiting(RateLimitPolicies.X)]`; minimal API: `.RequireRateLimiting(RateLimitPolicies.X)`.
  - Audit: na odbijanju se poziva `IdentityAuditProducer.LoginThrottledAsync` /
    `MfaThrottledAsync` (ugovor Audit modula, Tim 12). Neuspeo audit ne menja `429`.
  - Komponenta ne čita telo zahteva i ne čita ni ne menja naloge, lozinke, MFA tajne ni tokene.
  - Blokada naloga (Milan Milošev) je odvojen mehanizam: odbija sa `401 invalid_credentials`,
    a IP limiter sa `429`. Zajedno pokrivaju i napad sa jedne adrese na mnogo naloga (IP limit)
    i napad sa mnogo adresa na jedan nalog (blokada naloga).
- **Implementation status:**
  - Implementirano i testirano: sve četiri politike, particionisanje po IP-u, 429 odgovor,
    ForwardedHeaders, konfiguracija i validacija, audit odbijanja, uključivanje u `Program.cs`.
  - Login (`AuthController.Login`), MFA rute (`AuthController`) i promena statusa naloga imaju atribut.
  - Reset lozinke (IDN-04): endpoint još nije na `main`-u ([PR #144](https://github.com/owlCoder/security-lab/pull/144));
    vlasnik dodaje `[EnableRateLimiting(RateLimitPolicies.PasswordReset)]`.

## Component architecture

```mermaid
%%{init: {"flowchart": {"curve": "basis", "nodeSpacing": 40, "rankSpacing": 55}} }%%
flowchart LR
  C(["Klijent / browser"])

  subgraph API["Platform.Api"]
    PIPE["Correlation + routing<br/>US-15 CSRF<br/>ACC-05 Access"]
    FH["ForwardedHeaders<br/><i>isključen: KnownProxies prazno</i>"]
    RL{{"Rate limiter<br/>IdentityRateLimitPolicyCatalog"}}
    EP["AuthController<br/>Login · MFA verify/confirm<br/>AdminAccountsController<br/>status naloga"]
    REJ["OnRejected<br/>429 · Retry-After · no-store"]
    AUD["IdentityAuditProducer<br/>LoginThrottled · MfaThrottled<br/><i>rok 1 s, poseban scope</i>"]
    CFG["IdentityRateLimitOptions<br/>+ validator"]
    CNT[("Brojači po politici i IP<br/>u memoriji · sliding window")]
    LOG[("ILogger")]
  end

  ENV[("env<br/>RateLimiting__*")]
  ADB[("Audit baza<br/>Audit modul")]

  C -->|HTTP| PIPE --> FH --> RL
  RL <--> CNT
  RL -->|dozvoljeno| EP
  RL -->|prekoračeno| REJ
  REJ -->|"politika, IP, correlation ID"| LOG
  REJ --> AUD --> ADB
  REJ -->|"429"| C
  ENV --> CFG --> RL

  classDef actor fill:#eef2f7,stroke:#475569,stroke-width:1.5px,color:#0f172a
  classDef comp fill:#e0ecff,stroke:#2563eb,stroke-width:1.5px,color:#0f172a
  classDef limiter fill:#2563eb,stroke:#1e3a8a,stroke-width:2px,color:#ffffff
  classDef deny fill:#fde8e8,stroke:#dc2626,stroke-width:1.5px,color:#7f1d1d
  classDef store fill:#fff7e6,stroke:#d97706,stroke-width:1.5px,color:#78350f
  classDef ext fill:#f1f5f9,stroke:#64748b,stroke-width:1px,stroke-dasharray:4 3,color:#334155
  class C actor
  class PIPE,FH,EP,AUD,CFG comp
  class RL limiter
  class REJ deny
  class CNT,LOG,ENV,ADB store
  style API fill:#f8fafc,stroke:#94a3b8,stroke-width:1px
  linkStyle 5,9 stroke:#dc2626,stroke-width:2px
  linkStyle 4 stroke:#16a34a,stroke-width:2px
```

| Element | Fajl |
| --- | --- |
| Imena politika (ugovor prema drugim modulima) | `backend/Platform.Api/Modules/Identity/RateLimiting/RateLimitPolicies.cs` |
| Katalog politika: prozor i audit događaj | `backend/Platform.Api/Modules/Identity/RateLimiting/IdentityRateLimitPolicy.cs` |
| Veza politike i audit metode | `backend/Platform.Api/Modules/Identity/RateLimiting/ThrottledRequestAudit.cs` |
| Konfiguracija i validacija | `backend/Platform.Api/Modules/Identity/RateLimiting/IdentityRateLimitOptions.cs` |
| Registracija, middleware, particionisanje, 429, audit odbijanja | `backend/Platform.Api/Modules/Identity/RateLimiting/IdentityRateLimitingExtensions.cs` |
| Atributi na login i MFA akcijama | `backend/Platform.Api/Controllers/Identity/AuthController.cs` |
| Uključivanje u aplikaciju | `backend/Platform.Api/Program.cs` (`AddIdentityRateLimiting`, `UseIdentityRateLimiting`) |

Nova politika je jedan red u `IdentityRateLimitPolicyCatalog` (ime, prozor iz opcija, audit ili
`null`). Registracija, `Retry-After` i audit čitaju katalog, pa middleware ne treba menjati.

## Data flow diagram

```mermaid
%%{init: {"flowchart": {"curve": "basis", "nodeSpacing": 45, "rankSpacing": 60}} }%%
flowchart LR
  subgraph TB1["Granica poverenja 1 · klijent (nepoverljivo)"]
    U(["Korisnik / napadač"])
  end

  subgraph TB2["Granica poverenja 2 · proces Platform.Api"]
    P0(("0<br/>CSRF i Access"))
    P1(("1<br/>Utvrdi IP<br/>klijenta"))
    P2(("2<br/>Proveri limit"))
    P3(("3<br/>Odgovor 429"))
    P4(("4<br/>Audit<br/>odbijanja"))
    D1[("D1 Brojači<br/>po politici i IP")]
    D2[("D2 Konfiguracija<br/>pragovi")]
    D3[("D3 Aplikacioni log")]
    E["Endpoint<br/>prijava · MFA kod · status naloga"]
  end

  subgraph TB3["Granica poverenja 3 · Audit modul"]
    D4[("D4 Audit zapisi")]
  end

  U -->|"zahtev + opciono lažni X-Forwarded-For"| P0
  P0 -->|"403 bez CSRF tokena · ne broji se"| U
  P0 --> P1
  P1 -->|"IP konekcije / IPv6 /64<br/>X-Forwarded-For ignorisan"| P2
  D2 -->|"PermitLimit, WindowSeconds"| P2
  P2 <-->|"čitanje / umanjenje"| D1
  P2 -->|dozvoljeno| E
  P2 -->|prekoračeno| P3
  P3 -->|"politika, IP, correlation ID<br/>bez emaila, lozinke, koda"| D3
  P3 -->|"login / MFA politika"| P4
  P4 -->|"auth.*.throttled · Anonymous · Denied<br/>samo correlation ID"| D4
  P3 -->|"429 + Retry-After · generičko telo"| U

  classDef actor fill:#eef2f7,stroke:#475569,stroke-width:1.5px,color:#0f172a
  classDef proc fill:#e0ecff,stroke:#2563eb,stroke-width:1.5px,color:#0f172a
  classDef deny fill:#fde8e8,stroke:#dc2626,stroke-width:1.5px,color:#7f1d1d
  classDef store fill:#fff7e6,stroke:#d97706,stroke-width:1.5px,color:#78350f
  classDef ep fill:#e7f6ec,stroke:#16a34a,stroke-width:1.5px,color:#14532d
  class U actor
  class P0,P1,P2,P4 proc
  class P3 deny
  class D1,D2,D3,D4 store
  class E ep
  style TB1 fill:#fff5f5,stroke:#dc2626,stroke-width:2px,stroke-dasharray:6 4
  style TB2 fill:#f8fafc,stroke:#2563eb,stroke-width:2px,stroke-dasharray:6 4
  style TB3 fill:#fffbeb,stroke:#d97706,stroke-width:2px,stroke-dasharray:6 4
  linkStyle 1,7,11 stroke:#dc2626,stroke-width:2px
  linkStyle 6 stroke:#16a34a,stroke-width:2px
```

Legenda: plavo su procesi, narandžasto skladišta podataka, zeleno dozvoljen tok, crveno odbijanje; isprekidani okviri su granice poverenja.

Bitne odluke na granicama poverenja:

- Sve što dolazi preko granice 1 je nepoverljivo, uključujući `X-Forwarded-For`. Pošto su
  `KnownProxies` i `KnownNetworks` prazni, obrada tog headera je isključena i ključ brojača je
  uvek IP adresa konekcije (prazna lista u ASP.NET-u bi inače značila „veruj svima“).
- Telo zahteva (email, lozinka, TOTP kod) se ne čita i ne upisuje ni u D3 ni u D4.
- Prelaz u D4 (granica 3) nosi samo tip događaja, ishod i serverski correlation ID, ne IP adresu,
  nalog ni sesijski cookie. Akter je uvek `Anonymous`, čak i kada zahtev nosi cookie.
- Audit ima sopstveni rok i DI scope, nezavisno od `RequestAborted`: prekid klijenta ne otkazuje
  započet upis, a spor ili nedostupan Audit ne zadržava i ne menja `429`.
- Odbijen zahtev ne stiže do E: ne troši proveru lozinke, brojač blokade naloga ni brojač MFA
  zaključavanja.

## Security requirements

- **Server-side access checks:**
  - Limit se primenjuje u serverskom middleware-u pre izvršavanja endpointa. Klijent ne može da ga
    isključi ni da utiče na ključ particije, osim stvarnom IP adresom.
  - Sliding window sa 6 segmenata i `QueueLimit = 0` (nema čekanja u redu, odmah `429`).
  - Sve tri MFA rute dele jedan brojač po klijentu, pa promena rute ne daje nove pokušaje nad
    istim 6-cifrenim prostorom koda. MFA brojač je odvojen od login brojača.
  - CSRF (US-15) i Access (ACC-05) rade pre limitera: zahtev koji oni odbiju ne troši limit.
- **Input validation and sensitive data:**
  - Konfiguracija se validira pri startu (`ValidateOnStart`): `PermitLimit` 1–10 000,
    `WindowSeconds` 1–86 400, ispravne IP adrese i CIDR. Greška zaustavlja pokretanje aplikacije.
  - Pragovi su u okruženju, ne u kodu, i nisu tajne (ADM-04).
  - Log odbijanja sadrži samo politiku, IP/blok i correlation ID (AUD-03). Correlation ID je
    `HttpContext.TraceIdentifier`, isti u odgovoru, logu i audit zapisu (AUD-04).
- **Negative scenarios** (svaki ima automatski test):

| Pretnja / zloupotreba | Kontrola | Test |
| --- | --- | --- |
| Pogađanje lozinke velikim brojem zahteva | Limit po IP-u, `429` pre provere lozinke | `FailedLogins_AboveTheLimit_AreAnswered429_WithRetryAfter`, `ThrottledAttempt_NeverReachesThePasswordCheck` |
| Pogađanje 6-cifrenog TOTP koda | Limit po IP-u na sve tri MFA rute, pre `MfaService` | `WrongCodes_AboveTheLimit_AreAnswered429_WithRetryAfter` (3 rute), `ThrottledAttempt_NeverReachesTheCodeCheck` |
| Zaobilaženje MFA limita promenom rute | Jedan brojač za tri rute | `AllCodeRoutes_ShareOneCounterPerClient` |
| Napadač sazna da je pogodio lozinku/kod posle blokade | Ni tačna vrednost ne prolazi posle limita | `CorrectPassword_FromAThrottledClient_IsRejected_AndIssuesNoSession`, `ThrottledAttempt_NeverReachesTheCodeCheck` |
| Enumeracija naloga kroz odgovor limitera | Generičko, stabilno telo | `RejectionBodyIsGenericAndStable`, `Throttle429_IsIdenticalForExistingAndNonExistingEmail` |
| Zaobilaženje limita lažnim `X-Forwarded-For` | Obrada headera isključena; ključ je IP konekcije | `SpoofedForwardedForFromUntrustedSourceIsIgnored`, `ForwardedForFromUnlistedProxyIsIgnored`, `RotatingForwardedForHeader_DoesNotBypassTheLimit` (login i MFA) |
| Rotacija IPv6 adresa unutar bloka | Grupisanje po /64 | `Ipv6AddressesInSameSlash64ShareLimit` |
| Blokada drugih korisnika (pogrešna particija) | Odvojeni brojači po IP-u i politici | `DifferentClientsHaveSeparateLimits`, `Throttling_IsPerClient_*`, `LoginAndPasswordResetHaveSeparateCounters`, `LoginAndMfaHaveSeparateCounters`, `LoginAttempts_DoNotUseUpTheMfaLimit` |
| Tihi kvar zbog loše konfiguracije | Validacija pri startu | `InvalidConfigurationStopsStartup` (i za MFA), `ApiRefusesToStartWithInvalidLimit` |
| Email, lozinka ili TOTP kod u logu ili auditu (AUD-03) | Log i audit bez tela zahteva | `RejectionIsLoggedWithCorrelationIdButWithoutCredentials`, `ThrottledAttempt_IsLoggedWithCorrelationId_ButWithoutCredentials`, `ThrottledAttempt_WritesOneAnonymousMfaAudit_WithServerCorrelationAndNoSecrets` |
| MFA odbijanje zabeleženo kao odbijena prijava | Politika bira svoj audit događaj | `ThrottledAttempt_WritesOneAnonymousMfaAudit_WithServerCorrelationAndNoSecrets` |
| Nedostupan ili spor Audit propusti zahtev ili zadrži odgovor | Audit ne menja `429`; rok 1 s | `ThrottledAuditFailure_Keeps429AndDoesNotCheckPassword`, `ThrottledAuditFailure_Keeps429AndDoesNotCheckTheCode`, `AuditWriterIgnoringCancellation_DoesNotHoldThe429Response` (login i MFA) |

### Test scenariji (struktura iz poglavlja 8.1)

| Requirement ID | Preduslov | Akcija | Očekivano | Dokaz |
| --- | --- | --- | --- | --- |
| IDN-05 | Login limit 3 / 60 s; klijent `203.0.113.10`. | 4 prijave sa pogrešnom lozinkom zaredom na pravi `POST /api/auth/login`. | Prve tri `401`. Četvrta `429` sa `Retry-After` 1–60 s, `no-store`, `X-Correlation-ID`, kod `rate_limited`. | `FailedLogins_AboveTheLimit_AreAnswered429_WithRetryAfter`, prošao |
| IDN-05 | Klijent je potrošio login limit. | Prijava sa **tačnom** lozinkom. | `429`, bez sesijskog cookie-ja; verifier lozinke nije pozvan. | `CorrectPassword_FromAThrottledClient_IsRejected_AndIssuesNoSession`, prošao |
| IDN-05 / #270 | MFA limit 3 / 300 s; MfaPending sesija. | 4 pogrešna koda na `POST /api/auth/mfa/verify` (isto za `enroll/confirm` i `enroll/required/confirm`). | Prva tri `401 invalid_mfa`. Četvrti `429` sa `Retry-After` 1–300 s; `MfaService` nije pozvan. | `WrongCodes_AboveTheLimit_AreAnswered429_WithRetryAfter`, prošao |
| IDN-05 / #270 | MFA limit 3. | Po jedan pogrešan kod na svaku od tri MFA rute, pa četvrti na `mfa/verify`. | Četvrti zahtev `429`: rute dele brojač. | `AllCodeRoutes_ShareOneCounterPerClient`, prošao |
| IDN-05 / AUD-01 | MFA limit potrošen; zahtev nosi `X-Correlation-ID: client-correlation`. | Novi pogrešan kod. | Tačno jedan `auth.mfa.throttled`, `Denied`, `Anonymous`, serverski correlation ID iz odgovora; nema `auth.login.throttled`, koda ni tokena u auditu i logu. | `ThrottledAttempt_WritesOneAnonymousMfaAudit_WithServerCorrelationAndNoSecrets`, prošao |
| IDN-05 | Podrazumevana konfiguracija (`KnownProxies` prazno); limit 2. | 3 zahteva, svaki sa drugom lažnom adresom u `X-Forwarded-For`. | Header se ignoriše; treći dobija `429`. | `SpoofedForwardedForFromUntrustedSourceIsIgnored`, prošao |
| IDN-05 | Limit potrošen za postojeći i za nepostojeći email. | Po jedna prijava za svaki. | Oba odgovora `429` sa identičnim telom. | `Throttle429_IsIdenticalForExistingAndNonExistingEmail`, prošao |
| IDN-05 | Audit writer ne odgovara (ignoriše otkazivanje). | Zahtev preko limita. | `429` stiže za manje od 5 s; u logu `Throttled mfa audit timed out`. | `AuditWriterIgnoringCancellation_DoesNotHoldThe429Response`, prošao |
| IDN-05 | `RateLimiting:MfaVerify:PermitLimit = 0`. | Pokretanje aplikacije. | Aplikacija se ne pokreće (`OptionsValidationException`). | `InvalidConfigurationStopsStartup`, prošao |

**Poznata ograničenja:**

- Brojači su u memoriji: restart ih resetuje, a više instanci API-ja bi brojalo odvojeno.
  Blokada naloga (Milan Milošev) je u bazi i deli se između instanci.
- **Brojač je po IP adresi i deli ga svako iza iste adrese (NAT).** Svi korisnici iza istog
  NAT-a (laboratorija na fakultetu, dom) dele jedan login i jedan MFA brojač, a broje se i uspešni
  pokušaji. Zato je podrazumevani MFA limit 20 / 300 s: tek ako više od 20 pokušaja unosa koda iz
  iste mreže stigne u istih 5 minuta, ostali dobijaju `429`.
- **Zahtev bez sesije troši isti brojač.** `mfa/verify` i `mfa/enroll/required/confirm` nisu u
  `IdentityAccessActions.IdentityOwned`, pa se sesija proverava tek posle limitera. Neko na istoj
  adresi može sa 20 MFA zahteva bez sesije (ili 30 prijava) da potroši brojač svima iza te adrese
  dok prozor ne istekne. Pogađanje koda bez sesije nije moguće (`401 session_invalid`), pa je ovo
  rizik dostupnosti, ne pogađanja. Popravka je provera sesije pre limitera, što menja redosled u
  zajedničkom `Program.cs` i traži dogovor tima.
- **Limit se podešava bez izmene koda:** `RateLimiting__MfaVerify__PermitLimit` i
  `RateLimiting__MfaVerify__WindowSeconds` (isto za `Login`). Viši limit smanjuje problem sa NAT-om,
  ali ne i trošenje bez sesije; MFA zaključavanje naloga ostaje zaštita jednog naloga od pogađanja koda.
- Distribuirani napad sa mnogo IP adresa se ne zaustavlja po IP-u. Za jedan nalog ga zaustavlja
  blokada naloga (lozinka) i MFA zaključavanje naloga (kod).
- `UseIdentityRateLimiting` u `Program.cs` dolazi posle CSRF i Access middleware-a, a `UseRouting`
  se u njemu poziva drugi put. Funkcionalno je ispravno i pokriveno testovima; premeštanje ranije u pipeline traži
  dogovor jer je `Program.cs` zajednički.
- Audit nema ponavljanje ni outbox: tokom nedostupnosti Audit baze zapis o odbijanju nije garantovan
  (`429` jeste).

## Evidence of work

- **Changed files / commit / pull request:**
  - [PR #28](https://github.com/owlCoder/security-lab/pull/28) (KT1, mergovan 3. 11. 2026): IP limiter za
    prijavu i reset lozinke, ForwardedHeaders, konfiguracija, `Platform.RateLimiting.Tests`.
  - [PR #349](https://github.com/owlCoder/security-lab/pull/349) (KT2, #270), commit `df2ebd6`: politika
    `MfaVerify` na tri MFA rute, katalog politika, `auth.mfa.throttled` na odbijanju,
    `MfaEndpointRateLimitingTests`. Van IDN-05 fajlova: atribut na MFA akcijama u `AuthController` i
    `RateLimiting:MfaVerify:PermitLimit=1000` u zajedničkom test hostu `Platform.Identity.Tests`
    (svi njegovi zahtevi dolaze sa iste adrese).
- **Run instructions:**

  ```powershell
  dotnet test backend/Platform.RateLimiting.Tests
  ```

  Pravi API pipeline radi u memoriji, sa zamenjenim
  verifier-om lozinke, MFA servisom, sesijama i Audit writer-om.

  **Demo**, iz korena repozitorijuma:

  ```powershell
  ./scripts/idn05-demo.ps1
  ```

  Skripta prvo pokrene `Platform.RateLimiting.Tests` i ispiše rezultat po test klasi. Zatim izgradi i
  pokrene pravi `Platform.Api` na portu 5099 sa limitom 3 za prijavu i MFA, pa šalje prave HTTP zahteve:
  - `POST /api/auth/mfa/verify`: tri pokušaja stižu do provere, četvrti dobija `429` sa `Retry-After`;
    lažni `X-Forwarded-For` i druga MFA ruta dobijaju isto `429` (zajednički brojač);
  - `POST /api/auth/login` sa CSRF tokenom: login brojač je odvojen od MFA, posle tri pokušaja `429`;
  - aplikacioni log sadrži odbijanje sa politikom i correlation ID-jem, bez lozinke i koda.

  Na kraju zaustavi API i upiše rezultat u `TestResults/idn05-demo.json`. Bez Identity baze prijava pre
  limita vraća grešku baze umesto `401`; `429` posle limita je isti, jer limiter odbija pre baze.
  `-SkipTests` preskače testove, `-SkipLive` preskače pravi API.

  Primer konfiguracije:

  ```powershell
  $env:RateLimiting__Login__PermitLimit = "30"
  $env:RateLimiting__MfaVerify__PermitLimit = "20"
  dotnet run --project backend/Platform.Api
  ```

  | Ključ (env varijabla) | Podrazumevano |
  | --- | --- |
  | `RateLimiting__Login__PermitLimit` / `__WindowSeconds` | 30 / 60 |
  | `RateLimiting__MfaVerify__PermitLimit` / `__WindowSeconds` | 20 / 300 |
  | `RateLimiting__PasswordReset__PermitLimit` / `__WindowSeconds` | 10 / 900 |
  | `RateLimiting__AccountStatusChange__PermitLimit` / `__WindowSeconds` | 20 / 60 |
  | `RateLimiting__KnownProxies__0`, `__1`, ... | prazno |
  | `RateLimiting__KnownNetworks__0`, ... (CIDR) | prazno |

- **Tests and results** (30. 11. 2026, commit `df2ebd6`):
  - Lokalno, `dotnet test backend/Platform.RateLimiting.Tests`: **59/59 prolazi**
    (`MfaEndpointRateLimitingTests` 15, `LoginEndpointRateLimitingTests` 14, `RateLimitingHttpTests` 28,
    `ProgramRateLimitingTests` 2).
  - CI na PR #349 (GitHub Actions, job `backend`, sa PostgreSQL-om): `Platform.RateLimiting.Tests`
    59/59, `Platform.Identity.Tests` **881/881** (uključujući MFA integracione testove sa podignutim
    limitom), job zelen.
  - Pozitivni testovi: zahtevi unutar limita prolaze (`CorrectCode_WithinTheLimit_StillWorks`,
    `SuccessfulLogin_WithinTheLimit_StillWorks_AndTokenIsOnlyInTheCookie`, `EndpointsWithoutPolicyAreNotLimited`,
    `ApiStartsWithDefaultsAndHealthIsNotLimited`). Negativni testovi su u tabeli pretnji iznad.
  - Prvo pokretanje KT1 testova otkrilo je propust (prazna lista `KnownProxies` u ASP.NET-u znači „veruj
    svima“, pa je lažni `X-Forwarded-For` menjao ključ brojača); ispravljeno isključivanjem obrade headera
    dok su liste prazne.
- **Next steps:**
  - IDN-04: atribut `PasswordReset` na endpointu za reset lozinke kada bude na `main`-u.
  - Limiter ranije u pipeline-u, bez drugog `UseRouting`, uz dogovor oko `Program.cs`.

## Issue #270: MFA Audit ugovor (Luka Kukić)

> Ovaj odeljak je napisao Luka Kukić (AUD-01 integracija) i ostaje nepromenjen, osim
> stavke o HTTP limiteru koja je u međuvremenu završena.

Audit dopuna predlaže Timu 12 novi `auth.mfa.throttled` (`Denied`, `Anonymous`,
bez resursa, kursa i detalja) za HTTP odbijanje na `mfa/verify` i `mfa/enroll/confirm`.
`IdentityAuditProducer.MfaThrottledAsync` prima samo serversku korelaciju; ne čita
sesiju, nalog, IP adresu, tijelo zahtjeva, TOTP kod ili tajnu. Ovo nije događaj
`auth.mfa.verified/Denied` sa `attempt_limit`, koji opisuje MFA brojač po nalogu.

`IdentityAuditProducer.CreateAccountUnlockedDraft(targetId, passwordLockoutEnd,
mfaLockoutEnd)` pravi uspješan `account.unlocked` sa `lockoutKind` (`password`,
`mfa`, `both`) i `lockoutEnd` kao najkasnijim uklonjenim rokom u UTC. Ulazi moraju
biti stvarni rokovi blokada uklonjenih u transakciji, a ne vrijednosti iz HTTP
zahtjeva. Ako nijedna blokada nije uklonjena, metoda odbija pravljenje događaja.
Factory vraca `AuditMappingResult<AuditEventDraft>`: `Success` znaci pripremljen
dogadjaj, a `Failure` nosi razlog odbijanja, bez poslovnog izuzetka. Pozivalac
provjerava ovaj rezultat prije writera, a zatim `AuditWriteResult.IsRecorded`
prije commit-a. Detalji su u [Result Pattern dopuni](../REV-05-authorization/RESULT-PATTERN.md).
Detalj `lockoutKind` je dodatni, opcion u katalogu radi kompatibilnosti postojećih
producenata i istorijskih zapisa; novi tok otključavanja treba uvijek da ga šalje.

Postojeći password-only `UnlockAccount` sada koristi ovu factory metodu i
upisuje `lockoutKind=password` u istoj transakciji. Duplirani timestamp helper
je uklonjen. HTTP limiter i uklanjanje MFA blokade još nisu povezani. Preostala integracija u #270:

- Otključavanje: store vraća uklonjene rokove za lozinku i MFA; servis poziva
  factory, piše kroz `ITransactionalAuditWriter` u istoj transakciji i commit radi
  samo za `IsRecorded`. Testirati MFA-only, password-only, obje blokade i rollback
  pri grešci audita; zatim uspješnu prijavu novim važećim TOTP kodom.
- HTTP limiter: **urađeno u [PR #349](https://github.com/owlCoder/security-lab/pull/349)**
  (politika `MfaVerify`, `auth.mfa.throttled` na odbijanju, testovi u
  `MfaEndpointRateLimitingTests`); opis je u odeljcima iznad.
- Tim 12: pregled novog događaja i dozvoljenih vrijednosti `lockoutKind` prije
  spajanja. Nisu potrebne promjene Audit baze niti internih store/domain tipova.

Ugovorni testovi su `MfaLockoutAuditContractTests`; oni ne dokazuju budući HTTP
429 ili uklanjanje MFA blokade. `UnlockAccountTests` i HTTP/PostgreSQL test u
`AccountUnlockIntegrationTests` provjeravaju da postojeći password-only tok
stvarno upisuje `lockoutKind=password` zajedno sa uklonjenim rokom. Katalog ostaje
kompatibilan sa starim zapisima bez novog detalja; novi uspješni tokovi treba da
koriste factory kako bi slali i `lockoutKind` i `lockoutEnd`.

Za Tim 12 ostaje eksplicitna odluka da li je za `both` dovoljan najkasniji
`lockoutEnd`, ili je potreban i poseban MFA rok. Trenutni prijedlog šalje samo
najkasniji rok i ne uvodi dodatno polje bez dogovora.
