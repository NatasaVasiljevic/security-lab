# Upotreba AI alata — Marko Roksandić (REV-01, REV-02, REV-05)

Ovaj dokument ispunjava deo pravila 10.1 Pravila polaganja: upotreba alata veštačke inteligencije mora biti dokumentovana. Odnosi se samo na rad Marka Roksandića (GitHub `roksandicm`, tim 4) na REV-01, REV-02 i REV-05: kod u `backend/Platform.Api/Modules/RevisionReviews`, prateće testove i dokumentaciju.

Dokument ne tvrdi da student razume kod. To pravilo 10.1 traži odvojeno, a proverava se lično, na kontrolnim tačkama i odbrani, bez AI alata.

## 1. Alati

| Alat | Verzija | Upotreba | Proverljiv trag |
|---|---|---|---|
| Claude Code (desktop aplikacija, Windows) | Claude Opus 5.5 (`claude-opus-5-5`) | izmene koda, testova i dokumentacije; pokretanje build-a i testova; pregled PR-ova drugih; praćenje pomena na GitHub-u | commit-ovi sa `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>` (tabela u §2) |
| ChatGPT | verziju modela student nije zabeležio | prema izjavi studenta: izrada prve verzije REV-01, REV-02 i REV-05 API-ja i vezivanja revizije za kurs laboratorije | razgovori nisu deo repozitorijuma; commit-ovi `e3c8f035` i `70783de9` nemaju AI trag u poruci |

## 2. Šta je urađeno uz AI

| Commit / PR | Šta | Uloga AI-a |
|---|---|---|
| `e3c8f035` (#90), `70783de9` (#214) | REV-01, REV-02, REV-05 API, vezivanje revizije za kurs laboratorije | prema izjavi studenta, nastalo uz ChatGPT; student je kod preneo u repozitorijum, pokretao ga i testirao |
| `4b29f336` (#456) | opciono obrazloženje uz odobrenje, email u istoriji odluka | napisano u Claude Code-u (commit nosi `Co-Authored-By: Claude Opus 5.5`), po dogovoru sa Danielom Radovanovićem za UI iz #455 |
| `54579804` (#456) | prikaz ID-a kad čitanje e-maila ne uspe, test obrazloženja uz odobrenje | kod i testove napisao Claude Code, po predlogu iz review-a Daniela Radovanovića |
| `c300af10`, `ebead6c6` i završni commit #463 | Result Pattern u REV-05 API modulu: bez hvatanja i bacanja izuzetaka (#323), svaki javni ulaz vraća rezultat | kod, testovi i dokumentacija napisani u Claude Code-u, na osnovu zadatka studenta i pravila iz #323 i odeljka 5.2 |

Claude Code je u ovom radu čitao i pretraživao kod, menjao fajlove i pokretao `dotnet build` i `dotnet test`. Grane, commit-ove, push-ove i otvaranje PR-ova radio je samo posle izričitog odobrenja studenta, za svaki korak posebno.

Claude Code je pripremio i predloge review-a za PR #455 (Daniel Radovanović). Odluku o review-u i tekst objavljen na GitHub-u dao je student.

## 3. Provera

- Automatizovani testovi su stvarno izvršeni posle svake izmene, na PostgreSQL-u preko Testcontainers-a: `Platform.Laboratories.IntegrationTests`, `Platform.Laboratories.Tests` i `Laboratories.Tests`. Brojevi su navedeni u opisu odgovarajućeg PR-a.
- Statička provera pravila iz #323: `git grep -n -E "catch|Exception|throw" -- backend/Platform.Api/Modules/RevisionReviews` ne vraća ništa.
- Provera uz pomoć AI-a nije nezavisan dokaz. Spajanje traži review člana drugog tima i zeleni CI (odeljak 2.4).
- Student je lično, bez AI-a, ručno pokretao API (predaja, odobrenje i vraćanje revizije) i sam pokretao `dotnet test` lokalno.

## 4. Greške AI-a otkrivene tokom rada

- U `54579804` AI je dodao `catch (Exception)` u `ReviewService.Names`, a da nije proverio pravilo iz #323 da je upotreba izuzetaka zabranjena. Student je to uočio, a ispravljeno je u #463 preko `PersistenceOperation.RunAsync`.
- Prvi pregled posle #463 propustio je prinudne kastove rezultata (`(…Success)`) i `Guid.Parse`, koji bi u slučaju greške bacili izuzetak. Ispravljeno je u `ebead6c6`.
- Prva verzija #463 nije obuhvatila neobrađene izuzetke pri pozivima baze (odeljak 5.2). Svi javni ulazi su naknadno obmotani rezultatom.

## 5. Odgovornost studenta

- Određivanje zadataka, prihvatanje rezultata i svako odobrenje za commit, push i PR.
- Komunikacija sa drugim timovima (#405, #418, #307) i odluke o integraciji.
- Razumevanje, provera i sposobnost izmene koda bez AI-a (pravilo 10.1). Delovi koje treba umeti objasniti:
  - `PersistenceOperation.RunAsync`: čeka task sa `ConfigureAwaitOptions.SuppressThrowing` i čita samo status (`Success` / `Failure` / `Canceled`), bez hvatanja izuzetaka.
  - `ReviewService.Guarded`: zašto svaki javni ulaz vraća `500 storage_failure` umesto da pusti izuzetak, i zašto se transakcija pri tome poništava (`await using`).
  - `SaveFailure`: zašto se posle neuspelog upisa revizija čita svežim kontekstom i zašto je konflikt praktično nemoguć dok traje `FOR UPDATE`.
  - Testovi koji simuliraju kvar bez tipova izuzetaka (`int.Parse("…")`, baza na portu 1).
