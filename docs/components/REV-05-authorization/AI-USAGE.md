# AI usage — Luka Kukić

**Autor:** Luka Kukić · GitHub `kukicl03` · Tim 4

**Obim:** individualni doprinos autorizaciji REV-05 i Audit integraciji REV-05/IDN-05.

**Evidencija ažurirana:** 5.12.2026.

Dokument evidentira upotrebu AI pomoći prema odjeljku 10.1 Pravila polaganja.
Odnosi se na Lukin rad; ne opisuje alate koje su koristili drugi članovi tima.

## Korišteni alat

Korišten je **Codex (OpenAI)** u desktop aplikaciji, kroz razgovor i agentski rad
nad lokalnim repozitorijumom. Pomoć je obuhvatala čitanje i izmjenu fajlova,
pripremu testova, izvršavanje dozvoljenih provjera i Git operacija, pregled javnih
PR-ova te pisanje dokumentacije. Nije vođena potpuna evidencija modela i verzije
za svaku sesiju, pa se ne navodi jedna verzija kao alat cjelokupnog rada.

## Obim AI pomoći

| Oblast | Kako je alat korišten | Kako se rezultat provjerava |
| --- | --- | --- |
| Analiza zahtjeva | Razlaganje zadataka, tumačenje integracionih granica i poređenje sa kodom. | Specifikacija, javni ugovori i dogovori sa vlasnicima modula. |
| Kod i refaktorisanje | Prijedlozi i izrada dijelova implementacije, uključujući Audit mapiranje, adaptere i obradu neuspjeha rezultatom. | Diff, testovi, review i CI odgovarajućeg PR-a. |
| Testovi i dijagnostika | Pisanje/dorada pozitivnih i negativnih scenarija, pokretanje build-a i testova, analiza lokalnih i CI grešaka. | Izlaz stvarnog izvršavanja; razlikuju se unit, HTTP i PostgreSQL dokazi. |
| Pregled tuđih PR-ova | Analiza izmjena i priprema prijedloga komentara i preporuke za review. | Autor odlučuje koji komentar objavljuje i koju review odluku ostavlja. |
| DFD i dokumentacija | Izrada i uređivanje prikaza, imenovanje tokova, objašnjenja, linkovi, uputstva i PR opisi. | Poređenje sa implementacijom i vizuelni pregled; provjera lokalnih linkova. |
| Git priprema | Priprema grana, commit-a, push-a i PR-a u okviru zatraženih zadataka. | Istorija repozitorijuma i sadržaj objavljenog diff-a. |

AI je učestvovao i u pisanju koda i testova. Njegova upotreba nije bila ograničena
na pravopis ili prevođenje teksta. Ovaj dokument i prateća dokumentaciona dopuna
takođe su pripremljeni uz pomoć istog alata.

## Primjeri provjerljivog traga

| Promjena | Uloga pomoći i granica rezultata |
| --- | --- |
| [PR #324](https://github.com/owlCoder/security-lab/pull/324) | Priprema Result Pattern dopune Audit mapiranja, testova i dokumentacije. |
| [PR #512](https://github.com/owlCoder/security-lab/pull/512) | Priprema `account.locked` ugovora, mapiranja i testova isporuke. Ne predstavlja dokaz završene runtime outbox integracije. |
| [PR #558](https://github.com/owlCoder/security-lab/pull/558) | Objedinjavanje Lukinog DFD-a, uklanjanje prethodnih prikaza i preusmjeravanje povezanih dokumenata. |
| [Review diskusija #549](https://github.com/owlCoder/security-lab/pull/549) | Priprema review prijedloga i testne reprodukcije problema izbora laboratorije. Autor je objavljivao odabrane komentare. |

Tabela predstavlja primjere, a ne potpun spisak svake AI sesije. Prisustvo ili
odsustvo oznake alata u commit poruci nije potpuna evidencija njegovog korištenja.

## Odgovornost autora i granice dokaza

Luka ostaje odgovoran za prihvaćeni rad, njegovu ispravnost i bezbjednost, kao i
za sposobnost da samostalno objasni i izmijeni kod svog dijela. AI prijedlog,
prolazak testova ili tekst ovog dokumenta nisu dokaz ličnog razumijevanja.

Na odbrani treba samostalno objasniti eksplicitna prava, politiku nezavisnog
odobravanja, Audit kontekst, granicu transakcije, ponašanje pri kvaru i razliku
između pripremljenog događaja i potvrđenog upisa. Prema pravilima, upotreba AI
alata na kontrolnoj tački i odbrani zahtijeva izričito odobrenje asistenta.

AI review nije zamjena za propisani međutimski pregled. Izvršavanje provjera se
navodi samo kada je stvarno obavljeno, uz obim i verziju; stari rezultati se ne
predstavljaju kao nova kampanja. U dokumentaciju se ne prenose stvarne lozinke,
tokeni, cookie-ji ili lokalne tajne iz konfiguracije.

Za tehničke odluke vidjeti [README](README.md), [DFD](DATA-FLOW.md) i
[Result Pattern](RESULT-PATTERN.md). Pokretanje i demonstraciju opisuje
[KT2-DEMO](KT2-DEMO.md).
