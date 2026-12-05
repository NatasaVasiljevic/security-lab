# AUT-04 i AUT-07 — upotreba alata veštačke inteligencije

Pravila polaganja (10.1) dozvoljavaju alate veštačke inteligencije (VI) tokom izrade projekta: student odgovara za ispravnost, bezbednost i kvalitet tako dobijenog koda i mora sam da ga objasni, proveri i izmeni. Ovde je opisano kako ih je tim koristio.

## Pravila koja smo poštovali

- **VI predlaže, član odlučuje.** Predlog alata je polazna tačka. Član ga čita, menja po potrebi i tek onda primenjuje u svojoj grani.
- **Ništa ne ide na `main` bez provere.** Svaka izmena je u posebnoj grani, sa testom, prolazi CI i review pre spajanja, kao i kod pisan bez VI.
- **Provera pre push-a:** build, testovi modula (i nad PostgreSQL-om gde postoje), pregled diff-a i provera konflikata sa otvorenim PR-ovima.
- **Pravila projekta važe i za predloge VI:** bez izuzetaka za očekivane greške (#323), SOLID, isti `404` za zabranjeno i nepostojeće, odgovori nikad u logu, auditu ni odgovoru klijentu.
- **U alat ne idu tajne:** sadržaj `.env`, lozinke, stvarni ključevi i podaci korisnika. Demo odgovori i markeri u testovima su sintetički.
- **Svako objašnjava svoj kod.** Kod koji član ne ume da objasni ne ulazi u njegov PR.

## Po članu

| Član | Alat |
|---|---|
| Kovačević | Claude (Anthropic) |
| Gajić | ChatGPT (OpenAI) |
| Antonić | Claude (Anthropic) |
| Stojanović | ChatGPT (OpenAI) |
| Cvetojević | Claude (Anthropic) |
| Ferjuc | ChatGPT (OpenAI), Claude (Anthropic) |

Svi članovi su alat koristili na isti način: za pripremu izmena koda i testova za svoj deo, pregled PR-ova, proveru konflikata sa otvorenim PR-ovima, pisanje i usklađivanje dokumentacije i analizu nalaza bezbednosnog pregleda. Svaku izmenu je član sam primenio u svojoj grani, pokrenuo build i testove pre push-a, otvorio PR i odgovarao na review. Odluke o obimu i redosledu rada donosio je tim zajedno.
