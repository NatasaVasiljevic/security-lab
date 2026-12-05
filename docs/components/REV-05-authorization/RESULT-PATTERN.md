# Result Pattern: REV-05 i Identity Audit integracija

## Obim i dogovor

Ova dopuna za issue #323 obuhvata Lukine Audit producente i REV-05 adaptere.
Ne zatvara refaktor ostalih modula. Prema pojasnjenju asistenta, ocekivane greske
obradjuju se rezultatom; dozvoljeni su hvatanje tehnickih izuzetaka zavisnosti,
standardno otkazivanje preko CancellationToken i prekid pokretanja zbog
neispravne konfiguracije.

Dopuna 4.12.2026. dodatno uklanja eksplicitno hvatanje i bacanje iz navedenih
REV adaptera i HTTP limiter adaptera. To je strozi lokalni obim izmjene, a ne
tvrdnja da ranije pojasnjenje asistenta zabranjuje svaki tehnicki izuzetak.

`AuditMappingResult<T>` koristi zatvorene `Success` / `Failure` record tipove,
po uzoru na postojece rezultate revizijskog domena (`RevisionContentHash` i
`RevisionDecisionRecord`). Nakon premjestanja producenta kroz #327, nalazi se u
`Platform.Identity/Models/Audit`, sa namespace-om `Platform.Identity.Models.Audit`.
API koristi Identity model, a Identity ne referencira API. Nema nove zavisnosti
izmedju Identity i Laboratories domena. `Failure` nosi postojeci `AuditRejectionCode`.

Uspjesno pripremljen objekat nije dokaz trajnog upisa. Za upis i dalje vazi
javni Audit ugovor `AuditWriteResult` sa Recorded / Rejected / Unavailable.
Nema promjene tog ugovora, kataloga dogadjaja ili baze.

## Obrada rezultata

| Mjesto | Neuspjeh | Ponasanje pozivaoca |
| --- | --- | --- |
| CreateAccountUnlockedDraft | prazan ID ili nema uklonjene blokade | InvalidResource / InvalidDetailValue; UnlockAccount ne poziva writer i ne radi commit |
| AccountStatusChangedAsync | nepoznata enum vrijednost | AuditWriteResult.Rejected(InvalidDetailValue), bez poziva writera |
| CreateCompletedEvent | nepoznata REV akcija | UnknownEventType; ReviewService vraca 503 audit_unavailable i transakcija se ponistava |
| RevisionAuditContextProvider | nema HTTP konteksta | InvalidContext, bez konstruisanja izmisljene sesije ili korelacije |
| RevisionAccessAuditWriter.WriteOperationAsync | neuspjesan ili otkazan provider | PersistenceResult sa Success / Failure / Canceled; WriteResultAsync zadrzava AuditWriteResult kompatibilnost |
| AddRevisionAuditForwarding / AddRevisionRequestIdentity | nedostajuce ili nepodrzane registracije | AccessResult.Failure(InvalidConfiguration), bez djelimicne registracije; Program provjerava rezultat i zavrsava sa kodom 1 |
| IdentityRateLimitingExtensions | audit kasni, ne uspije ili ignorise otkazivanje | posmatran rezultat, rok od jedne sekunde i alarm; HTTP ostaje 429, a kasniji pad se posmatra do zavrsetka |
| UnlockAccount | kvar zavisnosti u operaciji ili obradi odbijanja | AccountOperationResult; neuspjela operacija daje Unavailable, odbijanje ostaje odbijanje, nema commit-a prije uspjesnog Audit upisa |
| AccountLockoutAuditMapper | nedostaje sacuvani ID/korelacija ili interval nije pozitivan | AuditMappingResult.Failure sa stabilnim kodom; bez pristupa skladistu, novog ID-ja ili zamjenske korelacije |

Kompatibilni `IAccessAuditWriter.WriteAsync` nema povratnu vrijednost. Njegov
REV adapter zato za neuspjeh emituje alarm `AccessAuditEventIds.Lost`; ne baca
poslovni izuzetak. Odbijena odluka ostaje odbijena. `RevisionAuditForwarder`
takodje obradjuje rezultat konteksta i cuva originalni Access audit tok.
Poruke novog adaptera ne sadrze tekst tehnickog izuzetka.

RevisionAccessAuditWriter, RevisionAuditForwarder i RevisionAuditContextProvider
su zadrzani kompatibilni adapteri pokriveni testovima; Program ih ne registruje.
Odbijanja u produkciji upisuje CentralAccessAuditWriter. Ova dopuna ne ukljucuje
stari forwarder u produkcioni tok.

Neuspjela priprema REV ili unlock dogadjaja loguje samo stabilni razlog i
serversku korelaciju. Odbijen nepoznat status loguje tip dogadjaja, razlog i
korelaciju. Tehnicka greska kompatibilnog REV adaptera sada loguje stabilan opis i
korelaciju, bez tipa, poruke ili objekta greske; Lost alarm ostaje zaseban.
PostgresTransactionalAuditWriter za nedostajucu transakciju vraca Unavailable;
ne otvara samostalnu transakciju i ne baca ArgumentNullException.

Uspjesni dogadjaji, Anonymous/User aktor, serverska korelacija i transakcioni
uslov `IsRecorded` ostaju isti. Standardno otkazivanje pozivaoca se propagira.

## Kompatibilnost i granice dopune 4.12.2026.

`PersistenceOperation.RunAsync` iz Laboratories sloja posmatra zavrsetak task-a
pomocu `ConfigureAwaitOptions.SuppressThrowing`. Api ga vec koristi u ReviewService-u;
isti mehanizam se koristi za REV audit adaptere i limiter. Synchronous provider
poziv se izvrsava unutar async funkcije, pa je obuhvacen i pad prije povratka task-a.

Identity ne dobija zavisnost od Laboratories infrastrukture. Za UnlockAccount
isti obrazac je lokalni `Helpers/Accounts/AccountOperation` sa rezultatom u
`Models/Accounts/AccountOperationResult`. Potrebno je i dalje razlikovati
otkazivanje od kvara. Kompatibilni javni metodi vracaju otkazan task preko
`Task.FromCanceled` kada to zahtijeva postojeci ugovor; ne prijavljuju lazni uspjeh.

U `UnlockAccount` se otkazivanje propagira samo ako je otkazan token zahtjeva.
Ako samo zavisnost vrati otkazan task dok je zahtjev aktivan, nezavrseno
otkljucavanje vraca `Unavailable` (HTTP 503), a Audit nakon vec donesenog
odbijanja cuva prvobitni ishod, npr. `Forbidden` (HTTP 403), uz alarm.
U oba slucaja nema commit-a. Regresioni testovi pokrivaju oba HTTP odgovora,
ishode servisa i stvarno otkazivanje zahtjeva tokom Audit operacije.

Forwarder posmatra zavrsetak originalnog writera prije dodatnog REV upisa,
a zatim zadrzava originalni ishod. To cuva raniju garanciju da se REV audit
pokusava i kada originalni writer ne uspije. Forwarder nije ukljucen u Program.

Limiterov odvojeni task dobija samo scope factory, vrstu dogadjaja, korelaciju i
nezavisni token. Ne zadrzava HttpContext ni request scope. Ako writer ignorise
rok, odgovor se oslobadja poslije jedne sekunde, a task zadrzava sopstveni scope
i posmatra kasniji zavrsetak; nema pristupa Task.Exception ili ContinueWith.

Navedeni testovi simuliraju kvar zavisnosti neuspjesnim parsiranjem unutar
async task-a, a otkazivanje otkazanim task-om. Provjeravaju rezultate, alarme,
rollback i HTTP odgovor. To simulira kvar biblioteke; ne dokazuje da bibliotekama
vise nije moguce da prijave kvar. Framework tipovi u ILogger.Log potpisima ostaju.
Ostali Identity servisi i standardna ValidateOnStart konfiguracija nisu ovim
proglaseni refaktorisanim.

### Otvorena design-time granica: RevisionSecurityDbContextFactory

Jedini preostali eksplicitni prekid u navedenim REV fajlovima je provjera
`REVISION_SECURITY_MIGRATION_CONNECTION_STRING` u design-time factory-ju. Nije
dio HTTP toka. EF namece `IDesignTimeDbContextFactory<RevisionSecurityDbContext>`
sa povratnim tipom `RevisionSecurityDbContext`, bez Result/Failure varijante.
Kada konekcija nedostaje, nema ispravnog konteksta koji factory smije da vrati.

Vracanje null bi prekrsilo ugovor i samo pomjerilo gresku u EF alat. Izmisljena
konekcija, runtime kredencijali ili druga baza bi promijenili sigurnosnu granicu.
Prekid procesa bi bio destruktivniji od postojece provjere. Zato ova jedna linija
ostaje vidljiva i ne predstavlja se kao rijesena provjera sa nula pogodaka.

Za asistenta: da li je dozvoljen postojeci prekid design-time komande kada
migraciona konfiguracija nedostaje? Ako nije, treba posebno dogovoriti zamjenu
design-time ulazne tacke alatom koji moze vratiti neuspjesan rezultat i izlazni
kod, uz ocuvanje odvojenih migracionih kredencijala. Ne zaobilaziti provjeru.

## Provjera

### Priprema `account.locked` ugovora

`AccountLockoutAuditMapper` priprema `AccountLockoutAuditMessage` (nacrt i Service
kontekst) iz vec sacuvanih cinjenica prelaza. Detalji su nepromjenljivi i vremena
normalizovana u UTC; ponovna priprema istih cinjenica daje isti Audit sadrzaj.
Pripremljena poruka nije dokaz potvrdjene blokade ili isporuke. Katalog, validator
i PostgreSQL testovi provjeravaju ugovor i ponovljenu isporuku; Identity outbox,
migracija, atomsko hvatanje prelaza i dispatcher ostaju zasebna implementacija.
Dogovor i granice su u [Audit ugovoru](../audit/CONTRACTS.md#password-lockout-transition-idn-05-accountlocked).

### Evidencija AI pomoci za ovu dopunu

Lukina dopuna `account.locked` od 4.12.2026. pripremljena je uz pomoc alata Codex:
predlog implementacije, testovi, pregled ugovora i priprema dokumentacije. Provjere
izvrsavanja ne zamjenjuju autorov samostalni pregled i objasnjenje koda na odbrani.
Finalni review zajednickog kataloga ostaje kod vlasnika S-02.
Cjelokupni obim AI pomoci za Lukin dio, provjere i odgovornost autora opisani su
u [AI-USAGE](AI-USAGE.md).

### Ranije provjere refaktora

Jedinicni testovi provjeravaju negativne rezultate, odsustvo poziva writera,
rollback otkljucavanja, alarm za izgubljen audit i propagaciju otkazivanja.
REV factory testovi provjeravaju i sva tri uspjesna poslovna dogadjaja.
Novi Identity testovi i obnovljeni REV adapter testovi koriste Moq; dodat je
samo testni paket Moq 4.21.0 u Platform.Tests, koji se vec koristi u Identity.

Kompletna provjera sa izolovanim PostgreSQL bazama pokrece se iz korijena:

```powershell
./scripts/audit/test-postgres.ps1
```

Obuhvata stvarne REV HTTP tokove, transakcioni Audit i Identity unlock testove.
Broj izvrsenih i preskocenih testova treba citati iz rezultata konkretne kampanje.

Lokalna Release provjera 30.11.2026, osnova main `e7903aed` sa ovom dopunom:
3306 proslo, 0 palo, 131 preskoceno (ukupno 3437). Svih 881 Identity i svih
84 Laboratories integracionih testova proslo je bez preskakanja. Skripta je
potvrdila obavezne Audit PostgreSQL fixture-e. Dopuna ne dodaje skip markere.
GitHub CI treba potvrditi na konkretnom PR-u. Ovi brojevi prethode naknadnoj
doradi po Noletovom review-u i nisu rezultat nove osnove main-a.

Naknadna provjera poslije Noletovog review-a, osnova main 715533fa: 3338 proslo, 0 palo, 131 preskoceno (ukupno 3469). Kompletna Release skripta potvrdila je obavezne Audit PostgreSQL fixture-e. Novi negativni testovi ne uvode preskakanje.
