# Upotreba AI alata — Tim 10 (ACC-02, ACC-07)

Prema pravilu 10.1, ovde piše za šta je tim koristio AI. Za sve što je urađeno uz AI odgovaraju članovi
tima i na odbrani to objašnjavaju sami. Zadaci su sa Tapiz Boards-a (tim10-oib).

## Ko je šta radio i gde je korišćen AI

| Član | Zadaci | AI alat i za šta |
| --- | --- | --- |
| Milana Popov | ACC-02-1 Modul Platform.Membership i baza; ACC-07-1 Jasna pravila delegacije; ACC-07-9 Potvrda da sve radi zajedno; podešavanje Tapiz board-a; seed, demo i uputstvo za pokretanje | Claude: pomoć pri kodu i testovima za ove zadatke, pregled ACC-02 i ACC-07, seed i demo skripte, uputstvo za pokretanje, ovaj dokument |
| Kristina Jovanović | ACC-07-8 Zapis kada delegacija istekne; dijagram arhitekture | Claude (Claude Sonnet 5.5): pomoć pri kodu za ACC-07-8 (commit `11a6d177`); AI asistent: pomoć pri dijagramu |
| Anja Sredojević | ACC-02-5 Provera pristupa zna ko je upisan u kurs; ACC-07-7 Pristup važi samo dok traje delegacija | AI asistent: pomoć pri kodu i testovima za ove zadatke, objašnjenja i pregled pre commit-a |
| Ivan Dobretić | ACC-07-3 Samo nastavnik upravlja delegacijama; DFD | AI asistent: pomoć pri kodu i testovima za ove zadatke, objašnjenja i pregled pre commit-a |
| Dunja Ostojić | ACC-07-1 Privremeni pristup ističe sam; ACC-07-5 Opoziv i pregled delegacija | AI asistent: pomoć pri kodu i testovima za ove zadatke, objašnjenja i pregled pre commit-a |
| Mateja Živković | ACC-02-2 Tabela članstva bez duplog upisa; ACC-07-2 Sačuvana istorija delegacija | AI asistent: pomoć pri kodu i testovima za ove zadatke, objašnjenja i pregled pre commit-a |
| Aleksa Mrđa | ACC-02-4 Samo nastavnik kursa može da upisuje studente; ACC-07-4 Davanje delegacije asistentu | AI asistent: pomoć pri kodu i testovima za ove zadatke, objašnjenja i pregled pre commit-a |
| Stefan Vujović | ACC-02-3 Upis studenta u kurs; ACC-07-6 Upravljanje delegacijama iz aplikacije | AI asistent: pomoć pri kodu i testovima za ove zadatke, objašnjenja i pregled pre commit-a |

AI je korišćen kao pomoć: predlozi koda, objašnjenja i pregled. Svaki član je sam proverio, testirao i
commit-ovao svoj kod.

## Fajlovi koje je napisao AI

- `scripts/team10/` (seed i demo skripte)
- `docs/components/ACC-02-ACC-07-pokretanje.md` (uputstvo za pokretanje)
- odeljak 6 u `README.md`
- ovaj dokument
- `docs/components/ACC-02-ACC-07-pretnje.md` (tabela pretnja–kontrola–test–dokaz)

## Kako smo proverili

Skripte smo pokrenuli na računaru člana tima, nad pravom bazom: datum 04.12.2026, seed: PASS, demo: 29/29.
Ostali kod je proveren automatskim testovima (`backend/Platform.Membership.Tests`) i review-om drugih timova.
