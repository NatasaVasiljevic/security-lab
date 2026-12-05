# Upotreba AI alata (Tim 12, Audit: AUD-01, AUD-06)

Prema pravilu 10.1, ovde piše za šta je tim koristio AI. Za sve što je urađeno uz AI odgovaraju
članovi tima i na odbrani to objašnjavaju sami. Zadaci su sa Tapiz Boards-a (TODO: naziv table).
AI nije korišćen tokom kontrolnih tačaka ni odbrane.

Svaki član je svoj red napisao sam, u komentaru na pull request-u koji je dodao ovaj dokument.
Red u kome piše „Čeka unos člana“ član nije popunio do zaključavanja repozitorijuma.

## Ko je šta radio i gde je korišćen AI

| # | Član | Zadaci | AI asistent i za šta |
|-|-|-|-|
| 1 | Bogdan Pećanac | S-01 Skelet modula, solution i CI; S-18 Ažuriran model pretnji, matrica i DFD; S-21 Provera izdanja iz čistog klona; #336 Kompozicija bez izuzetaka | Čeka unos člana |
| 2 | Aleksandar Petrović | S-05 PostgreSQL skladište i ograničena uloga; S-16 Istorija samo za dodavanje; T13 Provera rezervne kopije; #326 Indeks istorije prijava; #336 Rezultati skladišta | Čeka unos člana |
| 3 | Mladen Kovačević | S-06 Writer sa pouzdanim kontekstom; S-12 Identity producenti; #336 Writer i validacija bez izuzetaka | Čeka unos člana |
| 4 | Konstantin Ristivojević | S-07 Upit nad događajima kursa; S-11 Dogovori sa drugim timovima; #336 Upit bez izuzetaka | Čeka unos člana |
| 5 | Bojan Kostić | S-08 Politika čitanja za kurs; S-15 Zaštita upita i zapis pregleda | Čeka unos člana |
| 6 | Nikola Zeković | S-09 PostgreSQL integracioni testovi u CI-ju; S-17 Regresioni testovi i dokazi za T01–T13 | Čeka unos člana |
| 7 | Vanja Jovanov | S-04 Model pretnji, bezbednosna matrica i DFD | Čeka unos člana |
| 8 | Nikola Jevtić | S-02 Ugovor, katalog događaja i validacija; S-03 Domenski zapis, registar odluka i KT1 obim; S-20 Dokument komponente i individualni doprinos; #336 `AuditEvent.Create` bez izuzetaka | AI asistent: predlog koda i testova za S-02, S-03 i #336; predlog teksta za `CONTRACTS.md`, `DECISIONS.md` i dokument komponente; provera činjenica u Git-u i na GitHub-u; nacrti review-a za pull request-ove drugih timova; objašnjenja i pregled pre commit-a |
| 9 | Aleksa Mandarić | S-11 Dogovori sa drugim timovima; S-13 Odbijanja pristupa u audit zapisu; S-14 Ruta za audit kursa | Čeka unos člana |
| 10 | Kristijan Oros | S-10 Kontekst korelacije zahteva; S-19 Demo podaci, demo skripta i README komande; #336 Korelacija bez izuzetaka | Čeka unos člana |

AI je korišćen kao pomoć: predlozi koda i teksta, objašnjenja i pregled. Za način upotrebe
pojedinog člana važi samo njegov red.
