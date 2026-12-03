# Upotreba AI alata — Član 2 (ACC-01 / ACC-06)

Ovaj dokument ispunjava deo pravila 10.1 („upotreba AI alata mora biti dokumentovana"). Odnosi se na rad Člana 2 (Git autor `Predrag Radanovic`, GitHub `Invincible-pedkeee`) na zadacima M2-01 do M2-10, završnim ispravkama (T1, RP-03, L4, T3, T4), M2-04-FINAL i završnim zadacima BL-INT-01-M2, BL-M2-01, BL-M2-04, BL-EXT-01, BL-EXT-02 (provera, bez koda), BL-SH-01-M2 i BL-DOC-01, urađenim od 2026-11-29 do 2026-12-02.

Upotrebu AI alata Člana 1 i ostalih autora Team 21 ovaj dokument **ne opisuje**; svaki autor je dokumentuje sam.

Dokument **ne tvrdi** da student samostalno razume kod. Pravilo 10.1 to traži odvojeno, a proverava se lično, na odbrani (§5).

## 1. Alati

| Alat | Verzija | Upotreba | Proverljiv trag |
|---|---|---|---|
| **Claude Code** (CLI, Windows) | model **Claude Opus 5.5** (`claude-opus-5-5`), prema konfiguraciji Claude Code sesije | implementacija koda, testova i dokumentacije; pokretanje build-a i testova; revizije; Git operacije uz odobrenje (§2) | commit-ovi M2 i završnih ispravki nose `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>` (vidi [README.md](README.md#doprinos-člana-2-i-istorija-commit-ova)) |
| **ChatGPT** | verziju modela student nije zabeležio | prema izjavi Člana 2: planiranje zadataka; analiza revizija; priprema instrukcija (promptova) za Claude Code; pregled commit-ova na GitHub-u; planiranje integracije | razgovori nisu deo repozitorijuma |

## 2. Podela rada

### a) Implementacija koju je generisao AI (Claude Code)
- Produkcioni kod, testovi i dokumentacija u commit-ovima M2-01 do M2-10, T1, RP-03, L4, T3, `19a80f43`, `75656269`, `a12a38b9`, `ed49b356`, `5ad4e5b3`, `4e5f0b79` i `1357fef7`, kao i ova izmena dokumentacije (BL-DOC-01), generisani su u Claude Code-u, na osnovu pisanih zadataka koordinatora i studenta. Navedeni commit-ovi nose `Co-Authored-By: Claude Opus 5.5`.
- Claude Code je čitao i pretraživao kod, menjao fajlove, pokretao `dotnet build`/`dotnet test`, `npm test`/`npm run build` i privremene PostgreSQL kontejnere. Git grane, commit-ove i push-ove je pravio **samo posle izričitog odobrenja** u zasebnom koraku.
- Za instalaciju zavisnosti (`npm ci`), pokretanje Docker Desktop-a i preuzimanje `postgres:17-alpine` image-a tražena je posebna saglasnost. Bez nje ništa od toga nije rađeno; na primer, `dotnet tool restore` nije pokrenut u T3.

### b) Provera uz pomoć AI-a
| Metod | Ko | Primer |
|---|---|---|
| Automatizovani testovi, stvarno izvršeni | Claude Code | brojevi, commit i datum u [README.md](README.md#poslednji-izmereni-rezultati-istorijski-commit-1357fef7) |
| Negativne kontrole i ciljani PostgreSQL pregled | Claude Code | BL-SH-01-M2: 5 namernih kvarova `GroupService`, svi otkriveni, fajl vraćen sa istim hešom; BL-M2-01: klasifikacija PostgreSQL grešaka (08xxx, 40003, 42601) |
| Mutaciona provera | Claude Code | privremeno kvarenje zaštite mora da obori test (provera nastavnika, concurrency token, provera kursa u adapteru, vrsta materijala i ograničenje na grupu u M2-04-FINAL); kod je posle vraćen i izgrađen iz početka |
| Pravi PostgreSQL | Claude Code | privremeni kontejner samo na loopback-u, baza po testu, provera da nije ostala nijedna test baza |
| Završni pregled pre commit-a | Claude Code, po zadatku studenta | pronađeni i ispravljeni defekti, npr. preširok `DbException` filter (M2-05), uspešna izmena prijavljena kao neuspela (M2-07), curenje test baze kada `SetUp` padne (M2-08), naziv kursa u poruci posle 403 (T1), statička provera koja je mogla da prođe naprazno (RP-03) |
| Analiza revizija i pregled commit-ova | ChatGPT, prema izjavi studenta | sadržaj tih pregleda nije zabeležen u repozitorijumu |

Provera uz pomoć AI-a nije nezavisan dokaz. Formalni PR review drugog tima za M2 grane **ne postoji** (vidi [HANDOFF.md](HANDOFF.md)).

### c) Odgovornosti studenta
- Određivanje i redosled zadataka, opseg i zabrane, i prihvatanje rezultata.
- Svako odobrenje za commit, push, instalaciju zavisnosti, Docker i preuzimanje image-a.
- Pregled commit-ova na GitHub-u, prema izjavi studenta uz pomoć ChatGPT-a.
- Odluke o integraciji i komunikacija sa drugim timovima (Issue #319, #320, #321).
- **Razumevanje, provera i sposobnost izmene koda bez AI-a** (pravilo 10.1). Ovaj dokument to ne dokazuje (§5, §6).

## 3. Poznata ograničenja i greške AI-a tokom rada
AI greške su postojale, a otkrivene su testovima ili pregledom. Primeri:
- Testovi napisani sa pogrešnom pretpostavkom: regex koji je pogodio dugme „+ Novi kurs", asercija koja je pogodila dva elementa „Arhiviran", poređenje CLR tipa enuma u T3.
- Dva pokretanja sa zastarelim build izlazom posle mutacione provere. Nisu bili stvarni padovi; posle build-a iz početka sve je prolazilo.
- Netačne tvrdnje u dokumentaciji ispravljene u pregledu: broj poglavlja specifikacije, test dokaz za asistenta pre L4, tvrdnja o konfliktima sa granama Člana 1, pogrešan datum izvršenja testova.

**Zaključak:** izlaz AI-a nije prihvatan bez provere, ali provera testovima nije isto što i razumevanje koda.

## 4. Granice dokumenta
- Ne sadrži sadržaj razgovora sa ChatGPT-om ni Claude Code-om.
- Ne tvrdi da je neki deo koda napisan bez AI-a; to može da navede samo student (§6).
- Ne tvrdi akademsku usklađenost.

## 5. Šta student mora sam da prođe pre odbrane
Pitanja su u reviziji pred odbranu. Najmanje sledeće delove:
- `IsDeleted` kao concurrency token i test sa `pg_stat_activity` (M2-01, M2-02, T3);
- `AssignmentGroupMembershipAdapter`: zašto samo GUID oblik "D", zašto se proverava i kurs (M2-03);
- zašto server odgovara 404 a ne 403, i kako CSRF token vezan za sesiju sprečava napad (M2-08);
- `Team21Result`, `useTeam21Action` i zaštita od zastarelih podataka (M2-06, M2-07, T1, RP-03);
- granice odgovornosti: šta ACC-06 štiti (reference materijala), a šta ne (sadržaj ASN/LAB);
- zašto audit mora u istu transakciju i zašto se commit radi tek posle potvrđenog upisa (BL-SH-01-M2);
- razlika „sigurno nije sačuvano“ i „nepotvrđeno“ tokom COMMIT-a, i zašto se nepotvrđena izmena ne ponavlja automatski;
- zašto `GroupService` za tehnički otkaz vraća 503, a `MaterialVisibilityService` 500;
- najmanja prava runtime uloge nad `audit.audit_events`.

## 6. Potvrda studenta (nije popunjeno; popunjava student lično)
- [ ] Verzija ChatGPT modela i obim upotrebe: _______________________________
- [ ] Delovi koda koje sam pisao ili menjao bez AI-a: _______________________________
- [ ] Prošao sam delove iz §5 i umem da ih objasnim i izmenim bez AI-a.
- Datum i potpis: _______________
