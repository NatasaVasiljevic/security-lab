# TOTP MFA enrollment i verifikacija

**Komponenta:** Identity
**Story:** US-17 — MFA uključivanje na backendu; US-18 — MFA provera pri prijavi
**Status:** US-17 i US-18 su implementirani u istom PR-u (#196). Obavezno uključivanje MFA za izabrane uloge (US-19) opisano je u odeljku 3.2 i u [ADR-US-19-mfa-role-policy.md](ADR-US-19-mfa-role-policy.md).

## 1. Obuhvat

US-17 pokriva:

- pokretanje enrollment-a samo za postojeću, važeću `Active` sesiju i uz ponovni unos trenutne lozinke
  (step-up, #252);
- generisanje TOTP tajne;
- formiranje `otpauth://` URI-ja;
- čuvanje pending enrollment-a bez aktiviranja MFA;
- potvrdu enrollment-a kodom;
- odbijanje ponovnog enrollment-a kada je MFA već aktivan;
- odbijanje novog enrollment-a dok prethodni pending enrollment nije istekao (jedan `INSERT ... ON CONFLICT`, pa i
  pod paralelnim zahtevima);
- zaštitu tajne u bazi i `Cache-Control: no-store` odgovore;
- audit enrollment događaja bez tajne, URI-ja, koda ili ciphertext-a.

US-18 pokriva proveru MFA koda tokom prijave (`MfaPending` tok), promociju sesije u
`Active`, ograničavanje pokušaja (lockout) i replay zaštitu (odeljak 7).

## 2. TOTP parametri

| Parametar | Implementirana vrednost |
|-|-|
| Algoritam | HMAC-SHA-1 |
| Dužina koda | 6 cifara |
| Period | 30 sekundi |
| Tolerancija vremena | jedan prethodni i jedan naredni interval |
| Secret | 20 slučajnih bajtova, Base32 |
| Provisioning | `otpauth://` URI |

TOTP helper koristi `Otp.NET`. QR kod se ne generiše niti šalje sa backend-a;
frontend ga generiše lokalno iz URI-ja.

## 3. Pokretanje enrollment-a

```http
POST /api/auth/mfa/enroll
Content-Type: application/json
Cookie: SecurityLab.Session=<active-session>

{ "password": "<trenutna lozinka>" }
```

Servis:

1. učitava sesiju preko `ISessionStore`;
2. prihvata samo neisteklu, neopozvanu sesiju nivoa `Active`;
3. odbija praznu lozinku ili lozinku dužu od 128 znakova (`400`, pokušaj se ne broji);
4. učitava email korisnika;
5. **step-up (#252):** proverava lozinku kroz `ICredentialVerifier` (isti put kao login), pre nego što pročita ili
   upiše bilo šta od MFA stanja. Pogrešna lozinka i zaključan nalog daju `401 invalid_mfa`, ne čuvaju pending
   enrollment i pišu odbijanje `auth.mfa.enrollment.started`;
6. odbija aktivan MFA;
7. generiše novu tajnu;
8. šifruje Base32 tajnu ASP.NET Core Data Protection-om;
9. u jednoj transakciji ponovo proverava sesiju i nalog pod lock-om (videti 4.1), pa čuva ciphertext, verziju
   ključa `1` i rok pending enrollment-a od 10 minuta;
10. vraća `MfaEnrollResponse` sa `otpauth://` URI-jem.

URI se vraća samo iz uspešnog enrollment odgovora. Ne čuva se ponovo u bazi
i ne piše se u audit.

### 3.1 Step-up lozinkom (#252)

Samo `Active` sesija nije dovoljna: ko ima ukraden session cookie mogao bi da uključi MFA sa svojim
authenticator-om, a vlasnik pri sledećoj prijavi ne bi prošao drugi faktor. Zato enrollment traži trenutnu
lozinku naloga iz sesije.

- `CredentialVerifier` naplaćuje pokušaj pre hash-a i broji pogrešnu lozinku u lockout naloga (IDN-05,
  `Identity:Lockout`), isto kao login. Step-up zato nije neograničeno pogađanje lozinke za onoga ko ima cookie.
  Zaključan nalog odbija i tačnu lozinku, i na enrollment-u i na login-u.
- Provera lozinke radi sa `CancellationToken.None`, a ne sa tokenom zahteva. Pokušaj je naplaćen pre hash-a, pa
  klijent koji prekine vezu tokom provere ne sme da preskoči lockout ni zapis o odbijanju (CONTRACTS.md, obaveza
  proizvođača 3).
- Audit razlikuje razloge odbijanja, a odgovor ne. Pokušaj koji dostigne prag `CredentialVerifier` već vraća kao
  `LockedOut`, pa se beleži kao `account_locked`, ne kao `invalid_password`. Sa pragom `MaxFailedAccessAttempts`
  (podrazumevano 5) niz pogrešnih lozinki zato daje `MaxFailedAccessAttempts - 1` puta `invalid_password` i jednom
  `account_locked`, a svaki sledeći pokušaj dok lockout traje, i sa tačnom lozinkom, još jednom `account_locked`.
- Tačna lozinka briše brojač neuspešnih prijava, kao i uspešan login.
- Lozinka se ne upisuje u log, audit ni odgovor. MVC na Trace nivou loguje argumente akcije kroz `ToString()`,
  pa `MfaEnrollRequest` prepisuje generisani `ToString()` record-a (`MfaEnrollRequest { *** }`), isto kao
  `LoginRequest` i `MfaVerifyRequest` (AUD-03, SEC-02).
- Potvrda (odeljak 4) ne traži lozinku ponovo: potvrđuje samo pending enrollment, a njega može da napravi samo
  enrollment koji je prošao step-up.

Lockout po nalogu ne opoziva postojeće sesije. Posle zaključavanja cookie i dalje važi za ostale rute, ali
enrollment i login odbijaju i tačnu lozinku dok lockout traje.

Mogući API ishodi:

| Ishod | HTTP | Kod |
|-|-|-|
| uspeh | 200 | telo sadrži URI |
| lozinka nedostaje ili je predugačka | 400 | `invalid_request` |
| pogrešna lozinka ili zaključan nalog | 401 | `invalid_mfa` |
| MFA već aktivan | 409 | `mfa_already_enabled` |
| pending enrollment postoji | 409 | `mfa_enrollment_pending` |
| sesija nije `Active` (npr. `MfaPending`) | 401 | `invalid_mfa` |
| sesija ne postoji, opozvana je ili istekla, ili je nalog blokiran (i kada se to desi posle provere middleware-a, 4.1) | 401 | `session_invalid`, cookie se briše |
| problem persistence-a | 503 | `mfa_unavailable` |

Napomena za enrollment ekran (US-20): `useAuth().request` u frontend-u na svaki `401` odjavljuje korisnika. Na ovoj
ruti to ne sme da važi za `401` sa `code: "invalid_mfa"`: ekran ga prikazuje kao „pogrešna lozinka“ i korisnik
ostaje prijavljen, jer sesija na serveru i dalje važi. Sesiju koja ne postoji ili je istekla odbija
`SessionCheckMiddleware` pre handler-a, sa `401` i `code: "session_invalid"`; samo taj kod znači odjavu. Isti odgovor
daje i sama ruta kada sesija nestane posle provere middleware-a (4.1).

Napomena za obavezni enrollment na login stranici (IDN-06): ovaj tok ne koristi `useAuth().request` i ne poziva
`/api/auth/me` da razlikuje pogrešan kod od istekle sesije. `MfaPending` sesija nije autentifikovana, pa provera preko
`/api/auth/me` ne bi pouzdano razlikovala te ishode. Potvrda čita `code` iz tela odgovora na `401`: `session_invalid`
vraća korisnika na prijavu, dok `invalid_mfa` znači da TOTP kod nije prihvaćen.

### 3.2 Obavezno uključivanje za izabrane uloge (US-19)

Uloge koje moraju imati MFA navedene su u `Identity:Mfa:RequiredForRoles` (`IMfaPolicy`, `RoleMfaPolicy`). Prijava
(lozinkom i OIDC) pravi `MfaPending` sesiju kada nalog ima uključen MFA ili njegova uloga traži MFA, a odgovor
prijave lozinkom ima `mfaEnrollmentRequired = true` kada uloga traži MFA, a nalog ga nema. Takav nalog uključuje MFA
preko dve nove rute, koje prihvataju samo važeću `MfaPending` sesiju:

```http
POST /api/auth/mfa/enroll/required
POST /api/auth/mfa/enroll/required/confirm
Cookie: SecurityLab.Session=<mfapending-session>
```

`MfaService.EnrollRequiredAsync` i `ConfirmEnrollRequiredAsync` imaju iste korake i ishode kao `EnrollAsync` i
`ConfirmEnrollAsync`, uz razlike:

- sesija mora biti `MfaPending` (`Active` se odbija sa `401`, pa se ne zaobilazi provera na `mfa/enroll`);
- uloga mora da traži MFA, a nalog ga još nema (`IsRequiredEnrollmentAsync`), inače `401 invalid_mfa`; sesija
  koja ne postoji, opozvana je ili istekla dobija `401 session_invalid` (4.1);
- sesija se u transakciji zaključava sa nivoom `MfaPending`;
- posle potvrde sesija ostaje `MfaPending`, a korisnik unosi sledeći kod preko `mfa/verify`;
- nema step-up lozinke iz odeljka 3.1: `MfaPending` sesiju pravi samo prijava, koja je lozinku (ili OIDC) upravo
  proverila.

Rute `mfa/enroll` i `mfa/enroll/confirm` i dalje puštaju samo `Active` sesiju, a `mfa/enroll` uz to traži trenutnu
lozinku (odeljak 3.1).

## 4. Potvrda enrollment-a

```http
POST /api/auth/mfa/enroll/confirm
Content-Type: application/json
Cookie: SecurityLab.Session=<active-session>

{ "code": "123456" }
```

Potvrda:

- zahteva važeću `Active` sesiju;
- zahteva postojeći i neistekli pending enrollment;
- dešifruje pending ciphertext;
- proverava šestocifreni TOTP kod;
- pri pogrešnom kodu ne menja MFA stanje;
- pri ispravnom kodu prebacuje pending ciphertext u aktivni ciphertext;
- postavlja `MfaEnabled = true`;
- postavlja poslednji potvrđeni time-step;
- briše pending ciphertext, verziju i rok.

Uključivanje je jedan uslovni `UPDATE` (`mfa_enabled = false`, isti pending ciphertext, neistekao rok) u
transakciji sa audit zapisom `auth.mfa.enabled`. Od dve paralelne potvrde prolazi samo jedna. Ako audit
zapis nije upisan, transakcija se ne commit-uje: MFA ostaje isključen, a odgovor je `503 mfa_unavailable`.

IDN-11 / IDN-18 (Tim 09): uključivanje MFA posle ponovnog unosa lozinke je osetljiva izmena, pa uspešna potvrda
rotira sesiju kroz port `ISensitiveChangeSessionRotation` (u istoj transakciji, vidi 4.0). Sesija dobija nov
token i nov CSRF token, a stari cookie se posle toga odbija (`401`). Rotacija se upisuje kao `session.rotated` sa
trigger-om `reauth_for_sensitive_change`, bez tokena i handle-a. Ako rotacija ne uspe (na primer, njen audit zapis
nije upisan), ništa se ne menja: MFA ostaje isključen, odgovor je `503 mfa_unavailable`, a cookie i CSRF token ostaju
isti, pa korisnik može da ponovi potvrdu sa novim kodom.

Odgovori potvrde:

| Slučaj | Status | `code` |
|-|-|-|
| uspeh: MFA uključen i sesija rotirana | 200 | (bez tela), nov session cookie i CSRF token |
| kod nedostaje | 400 | `invalid_request` |
| pogrešan ili ponovljen kod, nema važećeg enrollment-a, MFA već uključen | 401 | `invalid_mfa` |
| sesija ne postoji, opozvana je ili istekla, ili je nalog blokiran (4.1) | 401 | `session_invalid`, cookie se briše |
| problem persistence-a, audit zapis `auth.mfa.enabled` nije upisan, ili rotacija sesije odbijena ili nije auditovana | 503 | `mfa_unavailable`; cookie i CSRF ostaju isti |

### 4.0 Potvrda i rotacija sesije su jedna transakcija (IDN-11)

Uključivanje MFA posle step-up-a lozinkom je osetljiva promena potvrđena ponovnom autentifikacijom, pa se
sesija rotira (IDN-11 / IDN-18, okidač `reauth_for_sensitive_change`): stari cookie se od tada odbija, a klijent
dobija nov token i CSRF token vezan za novu sesiju. Uključivanje i rotacija su **jedna transakcija baze** na istoj
konekciji:

1. `MfaService.ConfirmEnrollAsync` otvara transakciju (`IMfaCredentialsStore.BeginAsync`), zaključava nalog i
   sesiju, radi uslovni `UPDATE` i upisuje `auth.mfa.enabled` (Success) kroz `ITransactionalAuditWriter`;
2. u istoj transakciji poziva port `ISensitiveChangeSessionRotation` (Identity interfejs) i prosleđuje mu otvorenu
   transakciju. Implementaciju porta daje SessionSecurity modul (Tim 09). Ugovor porta: zamena tokena i zapis
   `session.rotated` upisuju se u prosleđenu transakciju, a `null` znači da je rotacija odbijena i da pozivalac mora da
   uradi rollback. Ostale rotacije (prijava, promena privilegija) ne koriste tuđu transakciju;
3. commit ide tek kada je rotacija uspela. Kontroler tek posle commit-a postavlja nov cookie.

Zato važi „sve ili ništa“: ili je MFA uključen i sesija rotirana (stari token opozvan, oba audit zapisa sačuvana),
ili se ništa ne menja. Ako je rotacija odbijena ili njen audit nije upisan, transakcija se ne commit-uje: MFA ostaje
isključen, pending enrollment ostaje isti, stara sesija u bazi ostaje tačno kakva je bila (i opoziv koji je
rotacija možda upisala se poništava), a rollback briše i oba zapisa iz transakcije. Pošto se ništa nije promenilo,
odgovor je `503 mfa_unavailable`, a cookie i CSRF token ostaju isti: stara sesija i dalje važi i korisnik može da
ponovi potvrdu sa novim kodom. `MfaService` već drži lock aktivne sesije, pa je u praksi jedini razlog odbijanja
privremeni neuspeh upisa `session.rotated`. Odbijanje se zatim, van transakcije, beleži kao `auth.mfa.enabled`
Failure sa `reasonCode = session_rotation_failed`. Nema kompenzacije (uključi pa isključi): ona
bi ostavila prozor u kome je MFA uključen sa starom sesijom, a i samo poništavanje može da ne uspe.

### 4.0.1 Ponovljena potvrda ostaje `401 invalid_mfa` (namerno)

Kada je MFA već uključen, potvrda vraća isti `401 invalid_mfa` (isti status i isto telo) kao pogrešan kod ili
nepostojeći enrollment, a ne `409` i ne idempotentan uspeh. `enroll/confirm` nema step-up lozinkom, pa bi drugačiji
odgovor svakome ko ima samo session cookie otkrio da li je MFA uključen. Zbog transakcije iz 4.0 ponovljena potvrda
posle neuspele rotacije nalazi MFA i dalje isključen, pa zbunjujući „pogrešan kod“ posle greške više ne nastaje.

Prihvaćen rizik: grana „MFA već uključen“ odgovara pre TOTP provere, pa je nešto brža od pogrešnog koda. Razlika je
reda mikrosekundi i nije merljiva preko mreže, a endpoint je i ograničen po klijentu (`RateLimitPolicies.MfaVerify`).

### 4.1 Sesija i nalog u trenutku upisa (IDN-03, IDN-07)

Servis čita sesiju i nalog bez lock-a na početku zahteva. Blokiranje naloga ili opoziv sesije posle tog čitanja
ne sme da dozvoli upis. Zato enrollment, potvrda i verifikacija (poglavlje 7) prvo u svojoj transakciji pozivaju
`IMfaUnitOfWork.TryLockActiveSessionAsync`:

1. `SELECT ... FROM identity.accounts ... FOR SHARE`: nalog mora biti `Active`;
2. `SELECT ... FROM identity.sessions ... FOR NO KEY UPDATE`: sesija pripada nalogu, ima očekivani nivo
   (`Active` za enrollment i potvrdu, `MfaPending` za verifikaciju i za obavezno uključivanje, 3.2) i nije opozvana
   ni istekla.

Blokiranje (`ChangeAccountStatus`, `FOR UPDATE` naloga pa opoziv sesija) ili opoziv (IDN-07) koji je već u toku
čeka se, pa se vidi novo stanje. Onaj koji počne kasnije čeka commit. Redosled je uvek nalog pa sesija, isti kao
kod blokiranja, pa ne nastaje deadlock. Sesija se zaključava sa `FOR NO KEY UPDATE`, a ne sa `FOR SHARE`, jer je
verifikacija kasnije menja u istoj transakciji. Dva zahteva koja drže `FOR SHARE` čekala bi jedan drugog.

Ako provera ne prođe, ništa se ne upisuje:
- enrollment ne čuva pending tajnu i ne piše `auth.mfa.enrollment.started`;
- potvrda ne uključuje MFA i piše odbijanje `auth.mfa.enabled` sa `reasonCode = session_inactive`;
- verifikacija ne troši korak i ne promoviše sesiju (`auth.mfa.verified`, `session_inactive`).

Odgovor je isti kao odgovor `SessionCheckMiddleware`-a za nevažeću sesiju (IDN-07): `401` sa
`{ "code": "session_invalid" }`, `Cache-Control: no-store` i obrisan session cookie. Middleware proverava sesiju na
početku zahteva, a servis ponovo u transakciji; ako je sesija opozvana (administrator po handle-u, IDN-07; drugi
uređaj), istekla ili je nalog blokiran (IDN-03) između te dve provere, klijent odmah dobija `session_invalid` i vraća
korisnika na prijavu, umesto da jednom prikaže „pogrešan kod“. Isto važi za sesiju koju servis ne nađe ili nađe
opozvanu ili isteklu pre transakcije. Svih pet MFA ruta (`mfa/enroll`, `mfa/enroll/confirm`, `mfa/enroll/required`,
`mfa/enroll/required/confirm`, `mfa/verify`) mapira taj ishod (`MfaOutcome.SessionInvalid`) na isti odgovor.

`session_invalid` otkriva samo da sesija pozivaoca više ne važi, što bi middleware rekao već na sledećem zahtevu.
Ne govori ništa o MFA stanju, lozinci ni ulozi. Zato ostaju `401 invalid_mfa` sa zadržanim cookie-jem: pogrešna
step-up lozinka i zaključan nalog (3.1), nalog koji ne sme obavezni enrollment (3.2), sesija pogrešnog nivoa
(`MfaPending` na `mfa/enroll`, `Active` na `mfa/verify`), MFA koji nije uključen na `mfa/verify`, već uključen MFA
(4.0.1), pogrešan ili ponovljen kod i MFA lockout. Ostali neuspešni odgovori ne otkrivaju da li je problem bio u
tajni ili kodu.

## 5. Čuvanje tajne

Entitet `identity.mfa_credentials` koristi:

```text
mfa_enabled
totp_secret_ciphertext
totp_secret_key_version
pending_totp_secret_ciphertext
pending_totp_secret_key_version
pending_enrollment_expires_at
last_totp_time_step
mfa_failed_attempts
mfa_locked_until
```

TOTP tajna se ne hash-uje jer je server mora dešifrovati. Šifruje je samo
`ITotpSecretProtector` (`DataProtectionTotpSecretProtector`), sa stabilnim application name-om i purpose-om:

```text
SecurityLab / Identity / MfaTotpSecret / v1
```

U kontejneru nije registrovan običan `IDataProtector`, pa nijedan drugi modul ne može slučajno da dobije MFA
purpose. Drugi moduli prave sopstveni protector iz `IDataProtectionProvider`, sa svojim purpose-om.

### Ključevi (US-22)

Gubitak Data Protection ključeva znači da se nijedna sačuvana TOTP tajna ne može dešifrovati. Bez recovery
kodova i admin reseta svi MFA nalozi tada ostaju zaključani. Gde se ključevi čuvaju i čime se šifruju određuje
samo `AddMfaKeyRing` (`Composition/MfaKeyRing.cs`, opcije u `Options/Mfa/MfaKeyRingOptions.cs`). Poziva ga
`IdentityModule.AddIdentityModule`, koji registruje i Data Protection sa application name-om `SecurityLab` i
`ITotpSecretProtector`. Okruženje uzima iz registrovanog `IHostEnvironment`, koji host dodaje pre svih modula.
Kontejner bez hosta (`Platform.Coursework.AdminTool`) ga nema i ne koristi MFA, pa ne dobija key ring ni proveru
(`MfaKeyRingTests.AddIdentityModule_WithoutHostEnvironment_RegistersNoKeyRing`). Ako je `IHostEnvironment`
registrovan, ali ne kao instanca, start pada, da se key ring ne bi tiho preskočio
(`AddIdentityModule_HostEnvironmentThatIsNotAnInstance_Throws`).

| Podešavanje | Značenje |
|-|-|
| `Identity:DataProtection:KeysPath` | direktorijum za ključeve; van repozitorijuma, mora da preživi restart i ide u backup zajedno sa bazom (ADM-03, OPS-04) |
| `Identity:DataProtection:CertificatePath` | PFX sa privatnim RSA ključem (`ProtectKeysWithCertificate`); njime je šifrovan svaki ključ upisan u `KeysPath`. XML enkripcija sertifikatom ne radi sa ECDSA ključem |
| `Identity:DataProtection:CertificatePassword` | lozinka PFX-a; samo kroz environment varijablu, a u Development-u i `.env` ili user-secrets; nikad u repozitorijumu (ADM-04) |

Ključ na disku ne sadrži master key u čistom obliku, nego `encryptedSecret` šifrovan sertifikatom. Kopija
`KeysPath`-a i baze bez PFX-a ne otvara tajne. To važi i za ključeve koji su već u `KeysPath`: ključ upisan pre
nego što je podešen sertifikat (samo `KeysPath`, kako je bilo u #232) zaustavlja start, jer bi ga Data Protection
inače koristio do isteka, oko 90 dana, umesto da napravi šifrovan.

**Prelazak sa #232 (samo `KeysPath`).** Isprazniti `KeysPath` pre prvog starta sa sertifikatom. Tajne sačuvane
starim ključem više se ne mogu pročitati, pa ti nalozi ponovo prolaze MFA enrollment.

**Provera pri startu.** Van Development okruženja (`Production`, `Staging`, `Testing`) `KeysPath` i
`CertificatePath` su obavezni. API se ne pokreće u ovim slučajevima, a poruka greške ne sadrži lozinku ni sadržaj
ključa:

| Uslov | Test (`Composition/MfaKeyRingTests`) |
|-|-|
| podešavanja nedostaju | `AddMfaKeyRing_OutsideDevelopmentWithoutSettings_Throws`, `ApiHost_InProductionWithoutKeyRing_DoesNotStart` |
| podešeno je samo jedno od dva (i u Development-u) | `AddMfaKeyRing_OnlyOneSettingInDevelopment_Throws` |
| PFX fajl ne postoji | `AddMfaKeyRing_MissingCertificateFile_Throws` |
| lozinka nije dobra | `AddMfaKeyRing_WrongCertificatePassword_ThrowsWithoutRevealingIt` |
| sertifikat nema privatni ključ | `AddMfaKeyRing_CertificateWithoutPrivateKey_Throws` |
| ključ sertifikata nije RSA (npr. ECDSA; inače bi pao tek prvi enrollment) | `AddMfaKeyRing_EcdsaCertificate_Throws` |
| `KeysPath` ne može da se napravi | `AddMfaKeyRing_KeysPathThatCannotBeCreated_Throws` |
| `KeysPath` postoji, ali nije čitljiv ili upisiv | `AddMfaKeyRing_ExistingKeysPathWithoutReadAccess_Throws`, `..._WithoutWriteAccess_Throws` |
| postojeći ključ (`*.xml`) nije čitljiv, npr. posle restore-a sa drugim vlasnikom fajlova | `AddMfaKeyRing_ExistingKeyFileWithoutReadAccess_Throws` |
| postojeći ključ nije šifrovan sertifikatom (`masterKey` u čistom obliku) | `AddMfaKeyRing_KeyWrittenWithoutCertificate_Throws` |
| `*.xml` u `KeysPath` nije ispravan fajl ključa (posebna poruka, da oštećen restore ne liči na nedostajući sertifikat) | `AddMfaKeyRing_KeyFileThatIsNotXml_Throws` |

Pozitivni slučajevi: `ApiHost_InProductionWithKeyRing_StartsAndWritesEncryptedKeys` (pravi host u `Production`-u
sa ispravnim podešavanjem se pokreće i piše ključ u `KeysPath`),
`AddMfaKeyRing_FirstProtect_WritesKeysEncryptedWithTheCertificate` i
`TotpSecretProtector_NewInstanceWithTheSameKeyRing_ReadsTheSecret` (restart čita sačuvanu tajnu).

- Prava na `KeysPath` se proveravaju pri startu, a ne pri prvom enrollment-u. Data Protection čita key ring pri
  prvoj upotrebi, tada upisuje prvi ključ, a posle toga nov ključ otprilike svakih 90 dana. Upis se proverava
  pravim upisom privremenog fajla `.write-probe-<guid>.tmp`, koji se odmah briše, pa provera radi isto na
  Windows-u (ACL), Linux-u i macOS-u. Data Protection čita samo `*.xml`, pa probni fajl nikad ne smatra ključem.
- U Development okruženju bez podešavanja koristi se podrazumevani lokalni key ring frameworka.
- Data Protection loguje putanju fajla kad upisuje nov ključ (`FileSystemXmlRepository`, nivo Information).
  Putanja nije tajna, pa se taj log ne filtrira; ne sadrži sadržaj ključa ni lozinku.
- Test hostovi ne podešavaju ništa. `backend/Directory.Build.props` ubacuje `backend/TestShared/MfaTestKeyRing.cs`
  u svaki projekat čije ime se završava na `Tests`, a njegov `[ModuleInitializer]` jednom po test procesu, pre
  bilo kog hosta, postavlja `Identity__DataProtection__*` environment varijable: direktorijum i self-signed PFX u
  temp folderu, obrisane na kraju procesa. Folder koji ostane posle prekinutog procesa briše sledeće pokretanje
  kad je stariji od jednog dana. Već postavljene varijable se ne menjaju. Zato i novi host drugog tima, u
  `Production` ili `Testing` okruženju, radi bez izmena (`MfaKeyRingTests.AddMfaKeyRing_SharedTestKeyRingVariables_ProtectsSecret`).
  Test koji proverava start bez key ring-a gazi te varijable praznim vrednostima preko `UseSetting`.
- Živa HTTPS demonstracija (`Platform.Coursework.Demo`, `LiveApiProcess`) pokreće pravi API kao `Production`
  proces, pa pravi sopstveni PFX i `KeysPath` u svom privatnom direktorijumu. Oni preživljavaju restart API-ja
  i brišu se zajedno sa tim direktorijumom.
- Lokalno podešavanje i pravljenje PFX-a: `docs/DEVELOPMENT.md`, odeljak "MFA key ring".

### Zamena sertifikata i ključeva

Svaki ključ u `KeysPath` je šifrovan sertifikatom koji je bio podešen kad je ključ napravljen. `AddMfaKeyRing`
registruje samo trenutni sertifikat i ne prosleđuje prethodne u `UnprotectKeysWithAnyCertificate`. Posledice:

- **Drugi sertifikat:** postojeći ključevi ne mogu da se dešifruju, svaka sačuvana TOTP tajna postaje nečitljiva
  i MFA prijava tih naloga ne uspeva dok se ne vrati stari PFX. To važi i za obnovljen sertifikat sa istim
  ključnim parom, jer se thumbprint menja
  (`TotpSecretProtector_ReplacedCertificate_CannotReadTheSecretUntilTheOldOneIsBack`).
- **Drugi ili prazan `KeysPath`:** isto, tajne iz baze se ne mogu pročitati
  (`TotpSecretProtector_AnotherKeysPath_CannotReadTheSecret`). Nove tajne posle toga rade sa novim ključem.
- **Automatska rotacija ključa** (Data Protection, oko 90 dana) nije problem: stari ključevi ostaju u `KeysPath`
  i dalje dešifruju stare tajne, a nove se šifruju novim ključem.
- Stari PFX zato ostaje dostupan dok god u `KeysPath` postoji ključ šifrovan njime. PFX ide u backup, ali ne na
  isto mesto kao `KeysPath` i baza: ko ima sva tri, može da pročita TOTP tajne.
- Ako sertifikat procuri, napadaču trebaju još kopija `KeysPath`-a i baze. Bez podrške za rotaciju jedini izlaz
  je novi sertifikat sa praznim `KeysPath`-om i ponovni enrollment svih MFA naloga; oporavak pripada IDN-09,
  a administratorski reset MFA nije deo US-32.

Rotacija sertifikata bi se dodala opcionim podešavanjem, na primer
`Identity:DataProtection:PreviousCertificatePaths`, čiji bi se sertifikati prosledili u
`UnprotectKeysWithAnyCertificate`, a novi ključevi šifrovali samo trenutnim. To nije deo US-22.

## 6. Audit i poverljivi podaci

MFA audit ide kroz Audit modul (AUD-01), preko `IdentityAuditProducer`, jedine granice mapiranja
Identity ishoda u Audit katalog:

| Događaj | Ishodi | Kako se upisuje |
|-|-|-|
| `auth.mfa.enrollment.started` | Success | `ITrustedAuditWriter`, posle čuvanja pending enrollment-a (ništa još nije uključeno) |
| `auth.mfa.enrollment.started` | Failure (`invalid_password`, `account_locked`): odbijen step-up (#252) | `ITrustedAuditWriter`, sa `CancellationToken.None` (pokušaj je već naplaćen) |
| `auth.mfa.enabled` | Success | `ITransactionalAuditWriter`, u istoj transakciji kao uključivanje i rotacija sesije (4.0) |
| `auth.mfa.enabled` | Failure (`already_enabled`, `no_valid_enrollment`, `invalid_enrollment`, `invalid_code`, `session_inactive`, `session_rotation_failed`) | `ITrustedAuditWriter`; `session_rotation_failed` posle rollback-a (4.0) |
| `auth.mfa.verified` | Success | `ITransactionalAuditWriter`, u istoj transakciji kao consume koraka i promocija sesije |
| `auth.mfa.verified` | Failure (`invalid_code`, `replayed_code`, `invalid_secret`, `session_inactive`) | `ITrustedAuditWriter`, sa `CancellationToken.None` |
| `auth.mfa.verified` | Denied (`attempt_limit`): kod koji dostigne prag ili pokušaj dok traje lockout | `ITrustedAuditWriter`, sa `CancellationToken.None` |

MFA tok piše `reasonCode` uz svako odbijanje, samo sa vrednostima iz liste u `CONTRACTS.md` (producer metode).
Pogrešan ili ponovljen kod je `Failure`, kao pogrešna lozinka u `auth.login`; ograničenje pokušaja je `Denied`,
kao `auth.login.throttled`. Za korisnika je odgovor u oba slučaja isti `401 invalid_mfa`.

Uspeh bez audit zapisa ne postoji: ako zapis nije `Recorded`, nema commit-a i odgovor je `503`.
Odbijanje ostaje odbijanje i kada audit ne uspe (pravilo 2 iz `docs/components/audit/CONTRACTS.md`).
Zapis sadrži akter (`User`), nalog kao resurs, ishod, korelacioni ID i najviše `reasonCode`. Ne sme sadržati:

- Base32 tajnu;
- `otpauth://` URI;
- MFA kod;
- ciphertext;
- session token;
- lozinku (ni tačnu ni pogrešnu) iz step-up provere.

## 7. Verifikacija pri prijavi (US-18)

```http
POST /api/auth/mfa/verify
Content-Type: application/json
Cookie: SecurityLab.Session=<mfa-pending-session>

{ "code": "123456" }
```

- Login naloga sa uključenim MFA kreira `MfaPending` sesiju; kod se proverava samo za nju.
- Ruta nema `[AllowAnonymous]`: `SessionCheckMiddleware` odbija zahtev bez cookie-ja ili sa opozvanom ili
  isteklom sesijom (`401 session_invalid`) pre handler-a. Access politika `MfaVerificationPolicy` samo propušta akciju.
  Sesija koja nestane posle te provere dobija isti `401 session_invalid` i obrisan cookie iz handler-a (4.1).
- **Lockout:** dok je `mfa_locked_until` u budućnosti, kod se ne proverava (ni ispravan), pending sesija se
  opoziva, a odgovor je isti `401 invalid_mfa` kao za pogrešan kod.
- **Pogrešan kod:** jedan `UPDATE` povećava `mfa_failed_attempts`, a na pragu
  (`Identity:Mfa:Lockout:MaxFailedAttempts`) postavlja `mfa_locked_until` na
  `Identity:Mfa:Lockout:LockoutMinutes`. Zaključan nalog se ne broji; posle isteka lockout-a brojač kreće od 1.
  Na pragu se pending sesija opoziva.
- **Podešavanja lockout-a:** `Identity:Mfa:Lockout` (`MfaLockoutOptions`) je odvojeno od lockout-a lozinke
  (`Identity:Lockout`, IDN-05), pa promena IDN-05 podešavanja ne menja MFA. Podrazumevano je 5 kodova i 15 minuta.
  Granice su strože nego za lozinku: 1 do 10 kodova i 15 do 1440 minuta. Šestocifreni kod sa prozorom od jednog
  koraka ima 3 važeće vrednosti, pa granice dozvoljavaju najviše oko 960 pokušaja dnevno (oko 0,3% verovatnoće
  pogotka dnevno po nalogu), a podrazumevane vrednosti oko 480 (oko 0,14%). Vrednost van granica zaustavlja start
  (`MfaLockoutOptionsTests`).
- **Lockout lozinke (IDN-05) tokom MFA koraka:** `mfa/verify` ne proverava `lockout_end` naloga. `MfaPending`
  sesija znači da je lozinka već bila tačna pre lockout-a, a lockout lozinke ne gasi ni `Active` sesije, nego
  sprečava nove pokušaje lozinkom. Pogađanje koda ograničava MFA lockout.
- **Replay:** korak koji nije noviji od `last_totp_time_step` se odbija (isti i stariji).
- **Uspeh:** jedna transakcija: provera sesije i naloga pod lock-om (4.1), `UPDATE` koji upisuje korak samo ako je noviji i nalog nije zaključan
  (i briše brojač i lockout), opoziv `MfaPending` sesije (neopozvane, neistekle), nova `Active` sesija sa novim
  tokenom i handle-om i rokom iz `Session:AbsoluteLifetimeMinutes`, i audit zapis. Odgovor postavlja cookie nove sesije, pa
  cookie iz vremena pre drugog faktora posle toga dobija `401` (IDN-11, zaštita od session fixation).
  CSRF token je vezan za sesiju (US-15, `CsrfSessionBinding`), pa odgovor izdaje i novi token za novu sesiju,
  kao login. Token `MfaPending` sesije posle toga dobija `403 csrf_invalid`
  (`Verification_ValidCode_IssuesACsrfTokenForTheNewSession_AndTheOldTokenIsRejected`).
  Paralelni zahtev sa istim kodom čeka zaključan red, ponovo proverava `WHERE` i ne menja ništa.

## 8. Testovi

US-17 negativni testovi pokrivaju:

- enrollment bez tokena;
- enrollment iz `MfaPending` sesije;
- ponovno uključivanje aktivnog MFA;
- novi enrollment dok pending enrollment još važi;
- pogrešan kod;
- istekao enrollment;
- neispravan Data Protection ciphertext;
- odsustvo tajne u audit događajima.

US-18 i audit testovi (unit testovi u `backend/Platform.Identity.Tests/Services/Mfa/` i PostgreSQL testovi u `backend/Platform.Identity.Tests/Integration/Mfa/`) pokrivaju i:

- nova `Active` sesija posle uspeha, uz opozvanu pending sesiju i odbijen stari cookie
  (`Verification_ValidCode_*`);
- isti kod iz dve paralelne `MfaPending` sesije (tačno jedan uspeh) i stariji kod posle novijeg;
- dve paralelne potvrde enrollment-a (jedan uspeh);
- blokiran nalog ili opozvana sesija između čitanja i upisa, za svih pet MFA ruta (`401 session_invalid`, cookie
  obrisan, ništa nije upisano; `*_AccountBlockedBeforeTheWrite_*` čeka otvoreno blokiranje na lock-u,
  `*_SessionRevokedBeforeTheWrite_*`), a pogrešna step-up lozinka zadržava cookie i sesiju
  (`Enroll_WithWrongPassword_*`); grane servisa su u `MfaServiceSessionInvalidTests`;
- prag pogrešnih kodova, pa nova prijava lozinkom i ispravan kod (`401`), i uspeh posle `LockoutMinutes`;
- paralelne pogrešne kodove (tačan brojač, lockout tačno na pragu);
- nedostupan audit pri potvrdi i verifikaciji (`503`, ništa nije promenjeno);
- zapise `auth.mfa.enabled` i `auth.mfa.verified` u `audit` šemi bez koda, tajne i e-maila;
- svaki razlog koji servis piše prolazi pravi `AuditDraftValidator` (`MfaRefusals_WithEveryReasonTheServiceWrites_ShouldPassTheAuditContract`);
- potvrdu bez enrollment-a (`401`) i dva paralelna enroll-a (jedan `200`, jedan `409`, nijedan `500`);
- key ring (`Composition/MfaKeyRingTests`, odeljak 5 "Ključevi").

US-22 testovi (`Integration/Mfa/MfaSecretExposureIntegrationTests`) hvataju sve log zapise test hosta, na svim
nivoima, uključujući `Trace`, sa porukom, strukturiranim vrednostima, scope-ovima i izuzetkom. Oba audit writer-a
(`ITrustedAuditWriter`, `ITransactionalAuditWriter`) su Moq mock-ovi koji hvataju svaki draft i kontekst:

- kroz `mfa/enroll`, `mfa/enroll/confirm` i `mfa/verify` (uspeh, ponovljen kod, pogrešan kod do praga pokušaja)
  nijedan log zapis ni audit draft (`auth.mfa.*`) ne sadrži Base32 tajnu, `otpauth://` URI, TOTP kod ni šifrat
  (pending i aktivni);
- kad audit vrati `Unavailable`, `IdentityAuditProducer` upisuje tehnički alarm u log („Audit write failed“), za
  odbijanje (`401` ostaje) i za uspeh (`503`). Ni alarm ni ostali zapisi ne sadrže tajnu, kod ni šifrat;
- kontrolni test pokazuje da provera pronalazi tajnu upisanu u strukturiranu vrednost loga;
- tajna je samo u odgovoru na `mfa/enroll`. Odgovori (zaglavlja i telo) na confirm, verify, ponovljen verify,
  `/api/auth/me`, `/api/auth/sessions`, odbijen confirm i drugi enroll je ne sadrže, a ne sadrže ni kod. Nijedan
  odgovor, ni enroll, ne sadrži šifrat.

MVC na nivou `Trace` loguje argumente akcije kroz `ToString()`, a `record` ispisuje sva svoja polja. Zato
`MfaVerifyRequest` i `MfaEnrollResponse`, kao i `LoginRequest`, imaju `override ToString()` koji daje `***`
umesto koda i URI-ja (`MfaContracts_ToString_HideCodeAndUri`; Trace log oba MFA route-a pokriva i
`MfaLoggingIntegrationTests`).

Step-up (#252) testovi (`MfaServiceEnrollTests`, `MfaStepUpIntegrationTests`) pokrivaju:

- tačnu lozinku (`200`, `otpauth://` URI);
- pogrešnu lozinku (`401 invalid_mfa`, nema pending enrollment-a, brojač IDN-05 uvećan, MFA stanje se ne čita);
- lozinku koja nedostaje ili je predugačka (`400`, pokušaj se ne broji);
- pogrešne lozinke do praga: nalog se zaključava, pa enrollment i login odbijaju i tačnu lozinku;
- zapise `auth.mfa.enrollment.started` (`Failure`, `invalid_password` i `account_locked`) bez lozinke i e-maila.

## 9. Budući rad

Audit dopuna i preostala IDN-05 integracija iz #270 opisane su u
[IDN-05 — MFA Audit ugovor](IDN-05.md#issue-270-mfa-audit-ugovor).

US-32 primenjuje MFA politiku i na postojeće sesije. Na svakoj proveri `Active` sesije,
ako trenutna uloga zahteva MFA, a nalog nema uključen MFA, sesija se opoziva i zahtev dobija
`401`. Opoziv se beleži kao `auth.session.revoked` sa servisnim akterom i
`revocationCause=mfa_policy`, bez tokena ili identifikatora sesije. Nalog sa MFA,
neprivilegovana uloga i `MfaPending` sesija nisu pogođeni. Van Development-a nedostajuća
`Identity:Mfa:RequiredForRoles` konfiguracija zaustavlja pokretanje API-ja; eksplicitno prazna
vrednost ili prazan JSON niz je dozvoljen kada nijedna uloga ne zahteva MFA.

Recovery kodovi (IDN-09) i administratorski MFA reset nisu deo US-17. TOTP nije
phishing-resistant MFA; WebAuthn/passkeys mogu biti buduće poboljšanje.

HTTP rate limit (SEC-04) je uključen za `POST /api/auth/mfa/verify`,
`POST /api/auth/mfa/enroll/confirm` i `POST /api/auth/mfa/enroll/required/confirm`.
Sve tri rute dele politiku `identity-mfa-verify` i jedan brojač po klijentu (podrazumevano 20 pokušaja
u 5 minuta); prekoračenje vraća `429` pre poziva `MfaService` i ne troši MFA lockout po nalogu.
Start rute `POST /api/auth/mfa/enroll` i `POST /api/auth/mfa/enroll/required` nisu obuhvaćene ovom
politikom. Limiter i politika pripadaju IDN-05 (`Platform.Api/Modules/Identity/RateLimiting`).
Postojeća politika `identity-login` nije zamena: delila bi brojač sa prijavom, a njen `429` upisuje
`auth.login.throttled`.

Administratorsko otključavanje (IDN-05, `POST /api/admin/accounts/{id}/unlock`) briše aktivni lockout lozinke
(`lockout_end` i brojač u `identity.accounts`), aktivni MFA lockout (`mfa_failed_attempts = 0`,
`mfa_locked_until = NULL` u `identity.mfa_credentials`, #270) ili oba, u jednoj transakciji sa zapisom
`account.unlocked` (`lockoutKind` je `password`, `mfa` ili `both`). `409 account_not_locked` dolazi samo kada
nijedan lockout nije aktivan. MFA lockout je već opozvao pending sesiju, a otključavanje ne pravi sesije, pa se
korisnik posle otključavanja ponovo prijavljuje lozinkom i unosi nov kod. Detalji su u
[IDN-05-admin-unlock.md](IDN-05-admin-unlock.md).

Step-up lozinkom pre enrollment-a je rešen u #252 (odeljak 3.1). Ostaje da gubitak authenticator-a nema izlaz
dok ne postoje recovery kodovi (IDN-09). US-32 ne dodaje administratorski reset; on primenjuje MFA politiku na
postojeće sesije. Isključivanje MFA i ponovni enrollment, kada te rute budu dodate, treba da traže isti step-up.
HTTP rate limit ne pokriva start rute `POST /api/auth/mfa/enroll` i
`POST /api/auth/mfa/enroll/required`; potvrde enrollment-a jesu ograničene per-client politikom IDN-05.

`MfaPending` sesija koristi `Session:MfaPendingTimeoutMinutes` (5 minuta podrazumevano). Kada MFA verifikacija
uspe, nova `Active` sesija koristi `Session:AbsoluteLifetimeMinutes` (480 minuta podrazumevano), isto kao
`Active` sesija bez MFA; obe vrednosti su konfigurisane i validirane u okviru US-14.
