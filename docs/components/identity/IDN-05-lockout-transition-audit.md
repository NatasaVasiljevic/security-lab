# IDN-05 / AUD-01: audit stvarnog nastanka blokade

Status: **prijedlog za zajednicki review Identity i Audit vlasnika; nije implementacija**.
Osnova pregleda: main `5f385df9`, 3.12.2026. Ovaj dokument ne zatvara #270 i ne
tvrdi da je pouzdana isporuka vec uvedena.

## Problem potvrden u kodu

`CredentialVerifier` prvo poziva `ReserveAttemptAsync`, a nakon provjere lozinke
moze pozvati `LockIfLimitReachedAsync`. Obje metode u `EfCredentialStore` mogu
promijeniti nalog iz nezakljucanog u zakljucan. Trenutni povratni tipovi su `bool`
i `DateTimeOffset?`; ne prenose potvrdu da je bas taj poziv napravio prelaz.

`LoginService` kasnije dobija `CredentialResult.IsLockedOut` i zasebno poziva
`IdentityAuditProducer.LoginFailedAsync` sa `account_locked`. Taj rezultat postoji
i za kasniji pokusaj na vec zakljucanom nalogu. Zapis nije u transakciji promjene
blokade, a otkazivanje ili pad audita mogu nastupiti poslije promjene naloga.

Zato nije dovoljno preimenovati reasonCode, upisati jos jedan dogadjaj u
LoginService, dodati LogError ili iskljuciti cancellation token. Nijedna od tih
promjena sama ne povezuje trajni dokaz sa stvarnim prelazom.

## Predlozeno rjesenje: trajni outbox u Identity bazi

1. Identity storage potvrdi stvarni prelaz i sacuva njegov nepromjenljivi zapis
   u istoj PostgreSQL transakciji kao `lockout_end` i reset brojaca.
2. To mora pokriti **oba** mjesta nastanka blokade: rezervisanje pokusaja i
   zavrsetak neuspjele provjere. Vec zakljucan nalog i nepoznat email ne stvaraju
   novi zapis prelaza.
3. Za svaki novi prelaz jednom se odrede EventId, AccountId, serverska korelacija,
   pocetak i kraj blokade. Ne smije se koristiti novi EventId pri svakom retry-u.
4. Pozadinski proces cita nepotvrdjene zapise i upisuje ih kroz javni Audit ugovor.
   Nedostupan Audit ne uklanja bezbjednosnu blokadu; zapis ostaje za ponovni pokusaj.
5. Isporuka se potvrdi tek nakon `AuditWriteResult.IsRecorded`. Pad procesa poslije
   Audit upisa, a prije potvrde outbox-a, smije ponoviti isti zapis bez drugog
   dogadjaja. Paralelni dispatcher-i koriste lease/claim ili ekvivalentnu kontrolu.
6. Poslije pada procesa ili prekida HTTP zahtjeva potvrdeni outbox zapis ostaje
   u bazi. Praznjenje reda mora biti nezavisno od zivotnog vijeka HTTP zahtjeva.

Garancija je atomski sacuvan dokaz i ponovljiva isporuka kada se zavisnosti oporave,
a ne obecanje trenutnog Audit upisa dok je njegova baza nedostupna. Ako Identity
transakcija nije potvrdjena, ni blokada ni dokaz se ne smiju predstavljati kao
potvrdjen prelaz. Ne uvoditi rollback vec potvrdjene blokade zbog kasnijeg kvara
Audita niti dozvoliti prijavu zbog tog kvara.

## Prijedlog Audit ugovora za Tim 12

Ove vrijednosti su **predlog**, ne vec prihvacena izmjena kataloga:

| Podatak | Prijedlog |
| --- | --- |
| Tip | `account.locked`, odvojen od `auth.login/Failure` |
| Ishod | Success za izvrsenu promjenu stanja; login i dalje ima genericki neuspjeh |
| Akter | Anonymous za nepotvrdjenu prijavu; ciljni nalog nije automatski akter |
| Resurs | Account sa serverski potvrdjenim ID-jem |
| Korelacija | Jednom sacuvana serverska korelacija zahtjeva koji je napravio prelaz |
| EventId | Stabilan identifikator outbox dogadjaja |
| Detalji | `lockoutKind=password`, `lockoutStartedAt`, `lockoutEnd`; UTC i stroga allowlist-a |

Nema emaila, lozinke, cookie-ja, tokena, tijela zahtjeva, IP-a ili slobodnog teksta.
MFA prelazi nisu obuhvaceni ovom prvom isporukom: njihov izvor i `lockoutKind=mfa`
moraju zasebno biti potvrdeni sa vlasnikom MFA operacije.

AuditWriter sada odredjuje OccurredAt u trenutku upisa. Treba potvrditi da li je
to vrijeme evidentiranja, dok je originalni trenutak prelaza obavezan detalj
`lockoutStartedAt`, ili Audit tim nudi drugi javni ugovor. Ne mijenjati TimeProvider
cijelog hosta i ne pisati direktno u interne Audit tabele iz Identity modula.

Postojeci PostgresAuditEventStore prepoznaje ponovljeni ID sa istim sadrzajem;
HasSameContentAs ne ukljucuje OccurredAt. To je polaziste za deduplikaciju, ali
retry mora zadrzati sve ostale podatke. Konflikt ID-ja nije uspjeh: takav zapis
ostaje neisporucen uz alarm i zahtijeva istragu. Rejected ne brisati niti ponavljati
bez ogranicenja i vidljivog signala operateru.

## Podjela odgovornosti i potvrde prije implementacije

| Vlasnik | Potvrda / isporuka |
| --- | --- |
| Milan / IDN-05 storage | Granica stvarnog prelaza u obje metode; konkurentni upis i Identity migracija |
| Luka / Audit integracija | Mapiranje iz potvrdenog zapisa, bezbjedan retry i provjere sadrzaja dogadjaja |
| Tim 12 | Tip, ishod, akter, dozvoljeni detalji, vremenska semantika i deduplikacija javnog ugovora |
| Identity kompozicija | Dispatcher, zasebni scope-ovi, rokovi, backoff, runtime prava i restart |

Ovaj PR trazi review konkretnog prijedloga. Poslije potvrde slijedi kod sa
migracijom i testovima. Sam merge ovog dokumenta ne rjesava nedostatak u runtime-u.
MFA administrativno otkljucavanje iz #270 je druga operacija i ostaje zaseban posao.

## Obavezni kriterijumi testiranja buduce implementacije

| Slucaj | Ocekivani dokaz |
| --- | --- |
| Prag dostignut u LockIfLimitReachedAsync | Jedna blokada i jedan trajni zapis prelaza |
| Prag vec dostignut pri ReserveAttemptAsync | Isti dokaz; put se ne smije izostaviti |
| Paralelni pokusaji na pragu | Jedan dogadjaj za konkretan prelaz, bez novih zapisa za odbijene ponovljene prijave |
| Nepoznat nalog / vec zakljucan nalog | Nema novog dogadjaja prelaza |
| Blokada istekne pa nastane nova | Novi EventId i nova vremena; prethodni zapis se ne mijenja |
| Pad transakcije prije commit-a | Nema djelimicno potvrdene blokade ili outbox zapisa |
| Audit Unavailable | Blokada ostaje; pending zapis prezivi restart i kasnije se isporuci |
| Prekid HTTP zahtjeva poslije commit-a | Pending zapis ostaje; nema zavisnosti od odspojenog klijenta |
| Pad poslije Audit Recorded, prije potvrde outbox-a | Retry istog EventId ne pravi drugi Audit dogadjaj |
| Dva dispatcher-a | Nema gubitka ni duplog efekta; claim se oporavlja nakon pada |
| Audit Rejected / konflikt ID-ja | Nema lazne potvrde isporuke; bezbjedan alarm i sacuvan problem |
| Audit sadrzaj | Potvrdjen cilj, Anonymous akter, stabilna korelacija/vremena, bez tajni |

Integracioni testovi koriste zajednicki IntegrationTestBase i PostgreSQL fixture,
a zavisnosti koje simuliraju kvar koriste Moq. Ocekivane greske vracaju Result;
tehnicke greske zavisnosti se obradjuju na granici adaptera. Standardno otkazivanje,
provjera pocetne konfiguracije i namjerni negativni testovi prate postojeca pravila.

## Veze sa postojecim kodom

- [EfCredentialStore](../../../backend/Platform.Identity/Persistence/Credentials/EfCredentialStore.cs)
- [CredentialVerifier](../../../backend/Platform.Identity/Services/Credentials/CredentialVerifier.cs)
- [LoginService](../../../backend/Platform.Identity/Services/Login/LoginService.cs)
- [IdentityAuditProducer](../../../backend/Platform.Identity/Services/Audit/IdentityAuditProducer.cs)
- [Audit katalog](../../../backend/Platform.Audit/Contracts/AuditEventCatalog.cs)
- [AuditWriter](../../../backend/Platform.Audit/Application/AuditWriter.cs)
- [PostgresAuditEventStore](../../../backend/Platform.Audit/Infrastructure/Persistence/PostgresAuditEventStore.cs)
- [HasSameContentAs](../../../backend/Platform.Audit/Domain/AuditEvent.cs)
