# Status — Lukin dio REV-05 / IDN-05

**Autor:** Luka Kukić · Tim 4

**Pregled:** 5.12.2026, osnova `main` commit `c667b7ac`.

Ovo je pregled individualnog doprinosa i zajedničkih zavisnosti. Nije potvrda
završenosti cijelog tima, prolaska svih testova na ovoj osnovi ili ispunjenosti
svih uslova odbrane. Pokretanje i dokaze opisuje [KT2-DEMO](KT2-DEMO.md).

## Implementirano na pregledanoj osnovi

| Stavka | Implementacija / trag | Odgovornost |
| --- | --- | --- |
| REV akcije i eksplicitna kursna prava | Politike, serverski identitet, persistent grantovi i odbijanje bez fallback-a na globalnu ulogu. | Luka; Access javni ugovori. |
| Nezavisno odobravanje | Administrator/saradnik nema automatsko approve pravo; samoodobravanje zavisi od politike kursa i eksplicitnih prava. | Luka; domensko pravilo Matija. |
| Transakcioni REV Audit | `ReviewService` i `ITransactionalAuditWriter`; stanje, odluka, potvrda operacije i Audit potvrđuju se zajedno. | Markov API + Lukina integracija + Tim 12. |
| Audit odbijenog pristupa | Produkcioni centralni writer; Deny ostaje Deny uz alarm ako upis ne uspije. | Access/Audit vlasnici; Luka koristi ugovor. |
| Login i MFA HTTP throttling | Anonimni događaji i serverska korelacija; MFA limiter integracija iz [#349](https://github.com/owlCoder/security-lab/pull/349). | Nemanjin limiter; Lukin Audit ugovor i testovi. |
| Prijava zaključanog naloga | `auth.login/Failure` sa `account_locked`; Anonymous akter i nalog kao cilj. | Milanov lockout + Lukina Audit integracija. |
| Password administratorsko otključavanje | `account.unlock`, dodatna provjera administratora i zabrana samootključavanja; promjena i `account.unlocked` u istoj transakciji. | Milanov servis; Lukin Audit producent i politika. |
| MFA Audit ugovor | `auth.mfa.throttled`; `account.unlocked` podržava `password`, `mfa`, `both`. Dogovor je prihvaćen kroz [#301](https://github.com/owlCoder/security-lab/pull/301). | Luka i Tim 12; ugovor ne dokazuje izvršavanje svake operacije. |
| `account.locked` priprema i isporuka | Katalog, čisti mapper, validacija i testovi ponovljene isporuke iz [#512](https://github.com/owlCoder/security-lab/pull/512). | Luka i Audit vlasnici; runtime outbox je zaseban korak. |
| Status reader i modeli | Raspored Identity fajlova usklađen kroz [#309](https://github.com/owlCoder/security-lab/pull/309). | Luka, uz review vlasnika modula. |
| Result Pattern | Rezultati pripreme i operacija, razlikovanje kvara/otkazivanja, zadržana javna kompatibilnost. | [Detalji i design-time granica](RESULT-PATTERN.md). |
| DFD | Jedan dokument sa glavnim REV/login prikazom i zasebnom operacijom otključavanja. | [DATA-FLOW](DATA-FLOW.md), objedinjen kroz [#558](https://github.com/owlCoder/security-lab/pull/558). |

## Preostale zajedničke zavisnosti

| Stavka | Stanje na ovoj osnovi | Naredni korak |
| --- | --- | --- |
| Garantovan zapis nastanka password blokade | `account.locked` ugovor i mapper postoje. Nema runtime outbox-a/dispatcher-a u pregledanoj Identity implementaciji. | Milan/Identity obezbjeđuje atomsko čuvanje prelaza i poruke, uz retry/idempotentnost; povezivanje sa Timom 12. |
| MFA administratorsko otključavanje | [PR #547](https://github.com/owlCoder/security-lab/pull/547) je otvoren. Main još uklanja samo password blokadu. | Nakon merge-a uskladiti ovaj status, demonstraciju i napomenu dopunskog DFD-a; testirati MFA-only/both i rollback. |
| Ručna browser demonstracija | Testcontainers fixture-i pripremaju sintetske podatke za automatizovane tokove; to nije seed lokalne browser baze. | Za odabranu verziju pripremiti korisnike, pouzdan kurs laboratorije, politiku i eksplicitne grantove prema [uputstvu](KT2-DEMO.md). |
| Stari LAB podaci bez kursa | Bez pouzdanog kursa kreiranje revizije se odbija. | Vlasnici LAB/persistence podataka određuju ispravno dopunjavanje; ne izmišljati pripadnost u autorizaciji. |

`auth.login/Failure` sa `account_locked` opisuje odbijenu prijavu. Sam po sebi
nije dokaz trajno zabilježenog trenutka prelaza u blokadu. Takođe,
`account.status.changed` opisuje Active/Blocked/Archived i ne zamjenjuje
privremenu password/MFA blokadu.

## Razgraničenje odgovornosti

Lukin dio ne preuzima kompletan lockout algoritam, UI, skladište revizija niti
vlasništvo nad Audit tabelama. Za integraciju se koriste javni ugovori i review
odgovarajućih vlasnika. Za svaku buduću promjenu treba odvojeno dokazati stanje
resursa, upis događaja, rollback i ponašanje pri ponovljenom zahtjevu.

## Istorijska evidencija

| Osnova / provjera | Sačuvani rezultat | Granica dokaza |
| --- | --- | --- |
| 23.11.2026, `e2c97fe` i tadašnja dopuna | 158 ciljanih testova; puna backend kampanja 2370 prošlo, 0 palo, 70 preskočeno. | Ciljana grupa je sadržana u punoj kampanji; ne sabira se ponovo. |
| 19.11.2026, `b43cdd0`, PR #212 | 153 ciljana testa prošla. | Tadašnja REV autorizacija, REV HTTP i Identity Audit integracija. |

Ovo nisu brojevi testova današnjeg main-a. Raniji nalazi ostaju u
[TEST-EVIDENCE](TEST-EVIDENCE.md), [KT2-DEMO](KT2-DEMO.md) i
[RESULT-PATTERN](RESULT-PATTERN.md), uz datume i commit-e koje navode.
Korištenje AI pomoći opisano je u [AI-USAGE](AI-USAGE.md).
