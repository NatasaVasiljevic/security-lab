# ADR US-19: MFA obavezan za izabrane uloge

## Problem

Privilegovan nalog (administrator, nastavnik) ne sme da dobije potpunu (`Active`) sesiju bez drugog faktora.
Koje uloge moraju imati MFA određuje se konfiguracijom, ne izmenom koda. Trebalo je odlučiti i šta se dešava
kada korisnik dobije privilegovanu ulogu dok već ima aktivnu sesiju, kao i nekoliko graničnih slučajeva.

## Odluke

1. **Uloga dobijena usred sesije (US-32).** Na svakoj proveri postojeće sesije čitaju se status i uloga naloga,
   kao i `MfaEnabled`, u istom upitu. Ako je sesija `Active`, uloga zahteva MFA, a MFA nije uključen, sesija se
   opoziva i zahtev dobija `401`. `MfaPending` sesija se ne opoziva po ovom pravilu.
2. **Konfiguracija.** Lista je `Identity:Mfa:RequiredForRoles` (trenutno `Administrator`, `Teacher`).
   Imena se porede tačno, uključujući velika i mala slova. Nepoznato ime zaustavlja start API-ja
   (`MfaPolicyOptionsValidator`). Neprazna lista mora biti niz; u env promenljivama je to
   `Identity__Mfa__RequiredForRoles__0=Administrator`, `Identity__Mfa__RequiredForRoles__1=Teacher`.
   Pogrešno napisan ključ se smatra nedostajućom konfiguracijom i van Development-a zaustavlja pokretanje.
   Lista se čita i proverava jednom, pri startu (`IOptions<MfaPolicyOptions>`), pa izmena traži restart API-ja.
3. **Prazna ili nepostojeća lista.** Eksplicitno prazna vrednost znači da nijedna uloga ne mora MFA.
   Van Development-a nedostajuća lista zaustavlja pokretanje API-ja; podesite env promenljivu
   `Identity__Mfa__RequiredForRoles=` (bez indeksiranih podključeva) ili koristite prazan JSON niz (`[]`)
   ako nijedna uloga ne zahteva MFA. U PowerShell-u i `cmd` prazna dodela uklanja env promenljivu,
   pa tamo koristite JSON niz (`[]`) u `appsettings` fajlu.
   Development i dalje dozvoljava da lista izostane.
4. **Prijava.** Sesija je `MfaPending` ako korisnik ima uključen MFA ili ako njegova uloga traži MFA.
   Odgovor prijave dobija `mfaEnrollmentRequired = true` kada uloga traži MFA, a korisnik ga nema.
   Isto pravilo važi i za prijavu lozinkom (`LoginService`) i za OIDC prijavu (`FederatedLoginService`);
   ako se MFA stanje ne može pročitati, sesija se ne pravi.
5. **Obavezno uključivanje.** Nove adrese `POST /api/auth/mfa/enroll/required` i `/required/confirm` služe
   samo korisniku koji mora da uključi MFA, i imaju svoje metode u servisu
   (`MfaService.EnrollRequiredAsync`, `ConfirmEnrollRequiredAsync`). Kapija pristupa ih propušta, a odluku
   donosi `IsRequiredEnrollmentAsync`: sesija mora biti važeća `MfaPending`, uloga mora da traži MFA, a
   korisnik ga još nema. `Active` sesija se ovde odbija, pa ove adrese ne mogu da zaobiđu proveru na
   `mfa/enroll` (na primer lozinku koju uvodi US-31). Postojeći MFA se ne može zameniti samo lozinkom.
   Postojeći `mfa/enroll` i `mfa/enroll/confirm` (`EnrollAsync`, `ConfirmEnrollAsync`) su nepromenjeni i
   puštaju samo `Active` sesiju.
6. **Posle uključivanja** sesija ostaje `MfaPending`; korisnik zatim unosi sledeći kod preko `mfa/verify`.
7. **`MfaPending` ne prolazi nigde drugde**: zaštićeni endpoint-i vraćaju `401`.

## Posledice i dokaz

- US-32 zatvara prozor između promene uloge i sledeće prijave: privilegovana `Active` sesija bez MFA se
  odbija na sledećem zahtevu. Opoziv se beleži kao `auth.session.revoked` sa servisnim akterom i
  `revocationCause=mfa_policy`, bez identifikatora sesije.
- Fail-closed provera hvata nedostajuću ili pogrešno mapiranu listu van Development-a; eksplicitno prazna
  vrednost ostaje dozvoljena kada nijedna uloga ne zahteva MFA.
- OIDC prijava posle uspeha radi preusmeravanje, pa klijent `mfaEnrollmentRequired` ne dobija u telu odgovora
  kao kod prijave lozinkom; ekran za taj tok je posao frontenda.
- Uključivanje sa samo lozinkom je rizik prvog uključivanja (ukradena lozinka nalogu bez MFA); ograničen je
  na uloge koje moraju imati MFA i na naloge koji ga još nemaju. Ko ima ukradenu lozinku takvog naloga može i
  da započne uključivanje i tako pravom korisniku blokira uključivanje do 10 minuta (`EnrollmentPending`).
- Rokovi se ne poklapaju (US-14): `MfaPending` sesija traje 5 min (`Session:MfaPendingTimeoutMinutes`), a započeto
  uključivanje 10 min (`EnrollmentLifetime`). Ko ne potvrdi kod za 5 min, posle nove prijave dobija
  `409 mfa_enrollment_pending` i ne može da dobije novi QR kod dok staro uključivanje ne istekne. Ako je stari QR kod
  već skenirao, potvrda kodom iz aplikacije i dalje prolazi. Poznato ograničenje, dok se rokovi ne usklade sa vlasnikom
  US-19 (`EnrollRequiredConfirm_AfterSessionExpiredAndNewLogin_AcceptsCodeFromFirstEnrollment`).
- Uloga se čita pre transakcije uključivanja i u njoj se ne proverava ponovo. Ako se uloga oduzme baš tada,
  uključivanje ipak prođe; posledica je samo da korisnik ima MFA.
- Greška baze pri čitanju uloge u `IsRequiredEnrollmentAsync` daje `500`, a ne `503 mfa_unavailable`, isto kao
  postojeća čitanja MFA stanja pre nje.
- `EnrollRequiredAsync` i `EnrollAsync` (i obe potvrde) imaju zajednički deo koji je zasad ponovljen, da bi
  `EnrollAsync` ostao isti kao pre i da bi se izbegao sudar sa US-31, koji ga menja. Posle US-31 zajednički
  deo se može izdvojiti u jednu privatnu metodu.

Testovi:
- `RoleMfaPolicyTests`: lista, prazna lista
- `MfaPolicyOptionsTests`: provera pri startu odbija nepoznato ime i pogrešna velika i mala slova
- `LoginTests`, `FederatedLoginServiceTests`: `MfaPending` ili `Active` prema ulozi i MFA stanju,
  `MfaEnrollmentRequired`; OIDC nalog sa uključenim MFA dobija `MfaPending`
  (`Login_LinkedIdentityWithMfaEnabledAndRoleNotRequiringMfa_CreatesMfaPendingSession`)
- `PasswordAndCredentialTests.VerifyAsync_ValidPassword_ReturnsTheRoleOfTheAccount`
- `MfaServiceEnrollTests`: `EnrollRequired_*` (uloga traži MFA, uloga ne traži, MFA već uključen,
  `Active` sesija se odbija) i `Enroll_WithMfaPendingSession_IsUnauthorized` (stari put ostaje samo `Active`)
- `MfaServiceConfirmTests`: `ConfirmRequired_WhenRoleRequiresMfa_EnablesMfa`, `ConfirmRequired_WithWrongCode_DoesNotEnableMfa`,
  odbijanja zbog uloge i već uključenog MFA
- `MfaServiceAuditTests.ConfirmRequired_WhenAuditIsUnavailable_DoesNotCommit_AndReturnsUnavailable`: nema audit zapisa, nema MFA
- `MfaEnrollmentIntegrationTests.EnrollRequired_WithMfaPendingSessionOfTeacher_ReturnsTotpUri` i odbijanja na `/required` i
  `/required/confirm` (uloga ne traži MFA, MFA već uključen; tajna i stanje se ne menjaju)
- `MfaEnrollmentIntegrationTests.Login_TeacherWithoutMfa_EnrollsThenVerifiesAndGetsActiveSession`: ceo tok kroz
  pravu prijavu i pravu konfiguraciju (prijava, uključivanje, potvrda, kod, `Active`)
- `MfaPendingAccessIntegrationTests`: `MfaPending` dobija `401` na tri zaštićene adrese i na admin adresi (nalog `Administrator`);
  pozitivna kontrola: `Active` sesija na istim adresama ne dobija `401`