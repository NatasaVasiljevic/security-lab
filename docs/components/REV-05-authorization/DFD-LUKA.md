# DFD: Lukin doprinos u REV-05 / IDN-05

Autor: Luka Kukić. Vizuelna verzija: 3.12.2026.

Obim individualnog doprinosa: eksplicitna prava pristupa za REV-05 i integracija
sa javnim Audit ugovorima za revizije i IDN-05. Poslovni REV tok, login,
limiter, lockout algoritam i skladišta prikazani su kao povezane zavisnosti
drugih članova tima; njihovo prisustvo na dijagramu ne označava autorstvo.

![DFD: provjera prava, REV tok, login i Audit integracija](diagrams/luka-dfd-overview.png)

[Otvori SVG za uvećavanje i uređivanje](diagrams/luka-dfd-overview.svg).

## Kako čitati prikaz

- Pravougaonici izvan isprekidanog okvira su spoljni akteri, krugovi su procesi,
  a cilindri logička skladišta. Strelice prikazuju podatke i smjer prenosa.
- REV i LOGIN su dva prikaza iste serverske granice povjerenja, a ne odvojeni
  sistemi. Granica je svjetlija od linija tokova radi čitljivosti.
- P4 i D4 su ponovljeni radi izbjegavanja ukrštanja linija. Predstavljaju isti
  Audit proces i isto logičko skladište, bez dodatnog servisa ili baze.
- Skladišta su logička: njihove fizičke transakcione granice objašnjava
  [detaljni DFD](DATA-FLOW.md).

## Šta je Lukin dio

| Oblast | Doprinos i pravilo |
| --- | --- |
| Prava nad revizijom | Serverski potvrđen identitet i eksplicitna prava za konkretnu operaciju i kurs. Administrator ili saradnik nema automatsko pravo odobravanja. |
| Samoodobravanje | Politika kursa određuje da li je potreban nezavisan pregledavac; potrebna prava se i dalje provjeravaju. |
| Audit revizija | Predaja, odobrenje i vraćanje mapiraju se u odgovarajuće događaje sa identifikatorom revizije i operacije. Poslovni tok potvrđuje promjenu tek nakon uspješnog transakcionog Audit upisa. |
| Audit odbijanja | Koristi se centralni Access/Audit tok; odbijen pristup ostaje odbijen i kada upis nije dostupan, uz tehnički alarm. |
| IDN-05 Audit | Prekoračenje IP limita daje anonimni `auth.login.throttled/Denied`. Prijava zaključanog naloga daje `auth.login/Failure` sa `account_locked`, anonimnim akterom i nalogom kao ciljem. |

Priprema događaja nije potvrda trajnog upisa. Za REV mutaciju bez `Recorded`
nema commit-a. Za 429 pokušaj Audit upisa je ograničen rokom i njegov neuspjeh
ne mijenja već nastali odgovor. Identitet i korelacija dolaze iz pouzdanog
serverskog konteksta, a lozinke, cookie-ji i tokeni ne ulaze u Audit detalje.

## Granice ovog dijagrama

Ovo je glavni sažeti prikaz individualnog doprinosa, ne detaljan prikaz cijelog
timskog sistema. Administratorsko otključavanje je zasebna operacija i ovdje
nije razrađeno. Dijagram ne predstavlja garantovan zapis trenutka nastanka
blokade kao implementiran: postojeći `account_locked` je zapis odbijene prijave.
Prijedlog trajnog evidentiranja prelaza razmatra se odvojeno sa Identity i Audit
vlasnicima. Nije dodan u prikaz kao završen runtime tok.

Za detaljne provjere i transakcije pogledati [DATA-FLOW](DATA-FLOW.md), a za
obradu rezultata [Result Pattern](RESULT-PATTERN.md).
