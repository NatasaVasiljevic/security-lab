# IDN-05 / AUD-01: audit stvarnog nastanka blokade

Status: **prijedlog za zajednicki review Identity i Audit vlasnika; nije implementacija**.
Osnova pregleda: main `5f385df9`, 3.12.2026. Ovaj dokument ne zatvara #270 i ne
tvrdi da je pouzdana isporuka vec uvedena.

Dopuna 4.12.2026. prati [odgovor Tima 12 na PR #431](https://github.com/owlCoder/security-lab/pull/431#issuecomment-7415450003).
Tim 12 podrzava outbox pristup i precizira Audit ugovor u nastavku. Review ove
dopune i potvrda Identity vlasnika jos su potrebni; novi tip nije uveden u katalog.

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
3. Za svaki novi prelaz jednom se odrede EventId, AccountId, Service akter,
   serverska korelacija, pocetak i kraj blokade. Sacuvaju se nepromjenljive
   vrijednosti potrebne za isti nacrt i AuditContext pri svakom retry-u.
4. Pozadinski proces cita nepotvrdjene zapise i upisuje ih kroz
   `ITrustedAuditWriter.WriteAsync(draft, context)` sa sacuvanim akterom i korelacijom.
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

Ovo prati D3 iz [Audit odluka](../audit/DECISIONS.md). Postojeci uzor za outbox,
stabilan EventId, trusted writer i potvrdu isporuke je
[AdministrationAuditRelay](../../../backend/Platform.Api/Modules/Administration/Integration/AdministrationAuditRelay.cs)
(ADM-08). Ne koristi se `ITransactionalAuditWriter` za direktan Audit upis pri
automatskoj blokadi: kasniji kvar Audita ne smije ponistiti tu zastitu.

## Prijedlog Audit ugovora za Tim 12

Vrijednosti su uskladjene sa odgovorom Tima 12; **nisu vec uvedena izmjena kataloga**:

| Podatak | Prijedlog |
| --- | --- |
| Tip | `account.locked`, samo za stvarni prelaz; `auth.login/Failure` sa `account_locked` ostaje za svaku odbijenu prijavu zbog blokade |
| Ishod | Samo `Success` za izvrsenu promjenu stanja |
| Akter | `Service`, `AuditActor.ForService(IdentityAuditPrincipal.ServiceActorId)`; sacuvan uz prelaz |
| Resurs | Obavezan `Account` sa serverski potvrdjenim ID-jem; nalog je cilj, ne akter |
| Kurs | Zabranjen (`CourseId = null`) |
| Korelacija | Jednom sacuvana serverska korelacija zahtjeva koji je napravio prelaz |
| EventId | Stabilan identifikator outbox dogadjaja |
| Detalji | Obavezni `lockoutKind=password`, `lockoutStartedAt` i `lockoutEnd`; oba vremena UTC, zatvorena lista kind vrijednosti za sada samo `password` |
| Writer | `ITrustedAuditWriter.WriteAsync(draft, context)`; kontekst iz sacuvanog Service aktera i korelacije |

Blokadu aktivira Identity politika, zato je akter `Service`. Poziv koji ju je
izazvao povezuje se sa svojim `auth.login/Failure` zapisom preko iste korelacije.
Ovo ne mijenja postojeci Anonymous akter dogadjaja `auth.login.throttled`.
Pozadinska obrada ne koristi `IAuditWriter`, jer nema HTTP zahtjev iz kojeg bi
uzela kontekst; ne prihvata aktera ili korelaciju iz proizvoljnog klijentskog ulaza.

Nema drugih detalja, pa ni `reasonCode`, emaila, lozinke, cookie-ja, tokena,
tijela zahtjeva, IP-a ili slobodnog teksta.
MFA prelazi nisu obuhvaceni ovom prvom isporukom: njihov izvor i `lockoutKind=mfa`
moraju zasebno biti potvrdeni sa vlasnikom MFA operacije.

### Vrijeme evidentiranja i stvarnog prelaza

`OccurredAt` ostaje serversko vrijeme kada Audit upise zapis; pozivalac ga ne
zadaje. Obavezni detalj `lockoutStartedAt` cuva stvarni trenutak nastanka blokade,
a `lockoutEnd` njen kraj. Isporuka moze kasniti, pa `OccurredAt` nije dokaz da je
blokada tek tada nastala. Pri ponovnoj isporuci vec sacuvan Audit zapis zadrzava
svoj `OccurredAt`. Ovu razliku treba unijeti u
[CONTRACTS.md](../audit/CONTRACTS.md) u implementacionom PR-u, kao kod ADM-08.
Ne mijenjati TimeProvider cijelog hosta i ne pisati direktno u interne Audit
tabele iz Identity modula.

### Deduplikacija i rezultat isporuke

Postojeca deduplikacija ne zahtijeva promjenu Audita. Za isti EventId i isti
sadrzaj `PostgresAuditEventStore` daje `AlreadyPresent`, sto writer vraca kao
`Recorded`; dispatcher tada smije potvrditi isporuku. Za isti EventId sa
drugacijim sadrzajem rezultat je `Rejected(EventIdConflict)`.

`HasSameContentAs` poredi tip, ishod, aktera, cilj, kurs, korelaciju, verziju seme
i sve detalje; `OccurredAt` se ne poredi (A6). Svaki retry zato mora poslati iste
sacuvane vrijednosti, ukljucujuci Service aktera i oba vremena blokade. Ne smije
ponovo generisati EventId, korelaciju ili lockoutStartedAt.

Samo `Recorded` potvrdjuje isporuku. `Unavailable` ostavlja zapis za ponovni
pokusaj uz backoff. `EventIdConflict` i ostali `Rejected` nisu uspjeh: zapis
ostaje neisporucen uz bezbjedan alarm i zahtijeva istragu. Ne brisati ga niti
ponavljati bez ogranicenja i vidljivog signala operateru.

## Podjela odgovornosti i potvrde prije implementacije

| Vlasnik | Potvrda / isporuka |
| --- | --- |
| Milan / IDN-05 storage | Granica stvarnog prelaza u obje metode; konkurentni upis i Identity migracija |
| Luka / Audit integracija | Mapiranje iz potvrdenog zapisa, bezbjedan retry i provjere sadrzaja dogadjaja |
| Tim 12 | Review ove dopune prema odgovoru na #431; u implementacionom PR-u katalog, sema, testovi kataloga/validatora i CONTRACTS.md; konacnu potvrdu kataloga daje @jevt1c (S-02) |
| Identity kompozicija | Dispatcher, zasebni scope-ovi, rokovi, backoff, runtime prava i restart |

Ovaj PR trazi review konkretnog prijedloga. Poslije potvrde slijedi kod sa
migracijom i testovima. Sam merge ovog dokumenta ne rjesava nedostatak u runtime-u.
MFA administrativno otkljucavanje iz #270 je druga operacija i ostaje zaseban posao.
Novi `account.locked` tip, njegova sema, testovi kataloga i validatora i unos u
CONTRACTS.md pripadaju implementacionom PR-u, ne ovoj dokumentacionoj dopuni.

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
| Isti EventId i isti sadrzaj | `AlreadyPresent` u skladistu daje writer `Recorded`; isporuka se smije potvrditi |
| Isti EventId i promijenjen sadrzaj | `Rejected(EventIdConflict)`; nema potvrde, zapis se cuva uz alarm |
| Odlozena isporuka | `lockoutStartedAt` ostaje stvarni trenutak prelaza; serverski `OccurredAt` pripada kasnijem Audit upisu |
| Dva dispatcher-a | Nema gubitka ni duplog efekta; claim se oporavlja nakon pada |
| Audit Rejected / konflikt ID-ja | Nema lazne potvrde isporuke; bezbjedan alarm i sacuvan problem |
| Audit sadrzaj | `Success`, obavezan Account cilj, Service akter sa IdentityAuditPrincipal.ServiceActorId, bez kursa, stabilna korelacija/vremena i samo tri dogovorena detalja |
| Nepodrzan detalj, ishod, akter ili resurs | Buduci testovi kataloga/validatora odbijaju neispravan ugovor; obuhvatiti reasonCode, lockoutKind=mfa i nedostajuca/neispravna UTC vremena |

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
