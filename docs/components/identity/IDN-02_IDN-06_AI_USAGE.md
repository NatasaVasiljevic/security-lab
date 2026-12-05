# Upotreba alata veštačke inteligencije: IDN-02 i IDN-06

**Tim:** 1 (IDN-02 Bezbedna prijava i odjava, IDN-06 MFA za izabrane grupe korisnika)
**Pravilo:** Pravila polaganja, odeljak 10.1 (način upotrebe AI alata dokumentuje se u projektnoj dokumentaciji)
**Obuhvat:** `backend/Platform.Identity`, `backend/Platform.Identity.Tests`, Identity delovi `backend/Platform.Api` i
frontenda, dokumentacija u `docs/components/identity/`

Ovaj dokument opisuje kako je tim koristio AI alate i kojim pravilima je taj rad bio ograničen. Ne opisuje ko je
koliko koristio koji alat: za svaki deo koda odgovara autor PR-a, bez obzira na to kako je kod nastao.

## 1. Alati

Tim je AI alate koristio kao pomoć pri pisanju koda, testova i dokumentacije, ne kao zamenu za projektovanje i
proveru:

| Vrsta alata | Primeri | Tipična upotreba |
|---|---|---|
| Agenti u repozitorijumu | Claude Code | izmene u više fajlova, pokretanje build-a i testova, refaktorisanje po pravilima iz `AGENTS.md` |
| Asistenti u editoru | GitHub Copilot | dopunjavanje koda i testova tokom pisanja |
| Chat asistenti u pregledaču | Claude, ChatGPT, Gemini | objašnjenja (TOTP, CSRF, Data Protection, EF Core), poređenje pristupa, pregled sopstvenog koda pre PR-a |

Osnove modula (model sesije, prijava i odjava, osnovni MFA tok `enroll`, `enroll/confirm`, `verify`, baza
integracionih testova `IntegrationTestBase`) članovi su postavili sami, a AI alati su korišćeni u kasnijim
proširenjima i ispravkama kroz PR-ove.

## 2. Pravila za agente su u repozitorijumu

Modularni monolit dele svi timovi, pa je najveći rizik upotrebe agenata to što agent kopira obrazac koji vidi u
okolnom kodu, i kada je taj obrazac pogrešan ili zastareo. Zato pravila nisu u glavi članova niti u promptovima,
nego u repozitorijumu, i važe jednako za ljude i za agente:

| Fajl | Šta propisuje |
|---|---|
| [`backend/Platform.Identity/AGENTS.md`](../../../backend/Platform.Identity/AGENTS.md) | šta ide u `Platform.Identity`, a šta u `Platform.Api`; raspored `<Layer>/<Feature>/` i namespace; registracija samo u `IdentityModule`; tipovi koji već postoje i ne smeju se duplirati; Result pattern umesto bacanja izuzetaka; kontrolna lista pre završetka izmene |
| [`backend/Platform.Identity.Tests/AGENTS.md`](../../../backend/Platform.Identity.Tests/AGENTS.md) | imena testova `Action_Setup_ExpectedResult`, AAA struktura, samo Moq (bez ručno pisanih fake klasa), jedan host i jedna baza za integracione testove (Testcontainers, Respawn, `IntegrationTestBase`), raspored test fajlova, kontrolna lista |
| `CLAUDE.md` u oba projekta | samo uvozi `AGENTS.md`, da bi Claude Code čitao ista pravila |

Agenti koji podržavaju `AGENTS.md` (Claude Code preko `CLAUDE.md`, Copilot, Codex, Cursor i drugi) čitaju pravila
sami. Kod dobijen iz chat asistenta član usklađuje sa istim pravilima pre commit-a.

Pravila su nastala iz stvarnih problema u PR-ovima, na primer:

- izuzeci u servisima zamenjeni su rezultatima (#323, #325), pa `AGENTS.md` izričito zabranjuje vraćanje
  `AccountNotActiveException` i navodi jedine dozvoljene slučajeve za `throw`;
- ručno pisani fake-ovi su uklonjeni jer se kvare pri svakoj izmeni interfejsa, pa test pravila dozvoljavaju samo
  `Mock<T>`;
- premeštanje Identity koda iz `Platform.Api` u `Platform.Identity` (#261) opisano je u `AGENTS.md`, da agent ne bi
  dodavao nove fajlove na staro mesto.

Kada pravilo nije bilo jasno ili je nedostajalo, menjan je `AGENTS.md` kroz PR, a ne samo kod.

## 3. Testovi polaze od bezbednosnih scenarija, ne od koda

Testovi se ne generišu tako da potvrde ono što kod već radi. Polazna tačka su kriterijumi prihvatanja iz
specifikacije i plana tima:

- IDN-02: posle odjave stara sesija više nije upotrebljiva;
- IDN-06: privilegovan nalog ne može da zaobiđe drugi faktor kada je obavezan;
- zajednički zahtevi SEC-01, SEC-02, SEC-03, SEC-04, OPS-02, OPS-07 i OPS-09.

Za svaki tok član prvo navodi scenarije napada i zloupotrebe, pa tek onda piše ili traži test. Primeri:

| Scenario | Gde je pokriven |
|---|---|
| stari kolačić posle odjave, istekla i opozvana sesija | `Integration/Sessions/` |
| fiksacija sesije, nov identifikator posle prijave i posle MFA | `Integration/Login/`, `Integration/Persistence/Sessions/` |
| zahtev koji menja stanje bez CSRF tokena | `Integration/Csrf/` |
| `MfaPending` sesija na zaštićenom endpoint-u | `Integration/Mfa/` |
| pogrešan, ponovljen i zakasneo TOTP kod, prag pokušaja | `Integration/Mfa/`, `Services/Mfa/` |
| privilegovan nalog bez MFA, promena uloge tokom postojeće sesije (US-32) | `Integration/Mfa/` |
| tajna, kod, lozinka ili token u odgovoru, logu ili audit zapisu | `Integration/Mfa/`, `Integration/Audit/` |

Test koji prolazi i kada se zaštita ukloni nema vrednost. Zato se kod novih bezbednosnih testova proverava da test
pada kada se provera u kodu privremeno isključi ili izmeni.

## 4. Čovek odlučuje i garantuje za kod

AI alat ne odlučuje o obimu, rešenju ni o tome šta pripada drugom timu. Za svaku izmenu:

- vlasnik storija određuje zadatak i rešenje, a veće odluke zapisuje u dokumentaciji
  ([`ADR-US-19-mfa-role-policy.md`](ADR-US-19-mfa-role-policy.md), [`IDN-02_TOTP_MFA.md`](IDN-02_TOTP_MFA.md));
- autor pregleda svaki predlog alata i odbacuje ono što ne odgovara specifikaciji, ugovorima drugih timova,
  pravilima iz `AGENTS.md` ili bezbednosnim zahtevima;
- PR prolazi CI i review člana koji nije autor, kao i međutimski review po odeljku 2.4 Pravila polaganja;
- grane, commit-ovi, push i spajanje rade se samo uz odluku člana, nikada automatski.

Pregled koji uradi AI alat nije zamena za review. Dokaz ispravnosti su automatizovani testovi, CI i review drugog
člana ili tima.

## 5. Šta se ne unosi u AI alate

U AI alate se ne unose lozinke, sesijski tokeni, TOTP tajne, MFA kodovi, ključevi za zaštitu podataka, sadržaj
`.env` i user-secrets fajlova ni lični podaci korisnika. Za primere se koriste razvojni nalozi i test podaci iz
repozitorijuma.

## 6. Odgovornost

Svaki član odgovara za ispravnost, bezbednost i kvalitet koda u svojim PR-ovima, uključujući kod nastao uz AI, i
mora umeti da ga samostalno objasni, proveri i izmeni. Na kontrolnim tačkama i odbrani AI alati se ne koriste
(odeljak 10.1 Pravila polaganja).
