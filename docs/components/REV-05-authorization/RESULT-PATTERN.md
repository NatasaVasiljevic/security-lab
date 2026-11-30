# Result Pattern: REV-05 i Identity Audit integracija

## Obim i dogovor

Ova dopuna za issue #323 obuhvata Lukine Audit producente i REV-05 adaptere.
Ne zatvara refaktor ostalih modula. Prema pojasnjenju asistenta, ocekivane greske
obradjuju se rezultatom; dozvoljeni su hvatanje tehnickih izuzetaka zavisnosti,
standardno otkazivanje preko CancellationToken i prekid pokretanja zbog
neispravne konfiguracije.

`AuditMappingResult<T>` koristi zatvorene `Success` / `Failure` record tipove,
po uzoru na postojece rezultate revizijskog domena (`RevisionContentHash` i
`RevisionDecisionRecord`). Nalazi se u API hostu i ne uvodi zavisnost izmedju
Identity i Laboratories modula. `Failure` nosi postojeci `AuditRejectionCode`.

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
| RevisionAccessAuditWriter.WriteResultAsync | kontekst ili upis nije dostupan | vraca eksplicitan AuditWriteResult; tehnicka greska providera postaje Unavailable |

Kompatibilni `IAccessAuditWriter.WriteAsync` nema povratnu vrijednost. Njegov
REV adapter zato za neuspjeh emituje alarm `AccessAuditEventIds.Lost`; ne baca
poslovni izuzetak. Odbijena odluka ostaje odbijena. `RevisionAuditForwarder`
takodje obradjuje rezultat konteksta i cuva originalni Access audit tok.
Poruke novog adaptera ne sadrze tekst tehnickog izuzetka.

Uspjesni dogadjaji, Anonymous/User aktor, serverska korelacija i transakcioni
uslov `IsRecorded` ostaju isti. Standardno otkazivanje pozivaoca se propagira.

## Namjerno zadrzani izuzeci

- IdentityAuditProducer i REV adapter propagiraju otkazivanje pozivaoca.
- AddRevisionAuditForwarding i RevisionRequestIdentity.Decorate provjeravaju
  registraciju servisa pri sastavljanju hosta.
- RevisionSecurityDbContextFactory zahtijeva konekciju za migracije.
- Identity ValidateOnStart zadrzava standardnu .NET provjeru konfiguracije.
- Testovi mogu simulirati pad baze ili otkazivanje izuzetkom zavisnosti.

## Provjera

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
GitHub CI treba potvrditi na konkretnom PR-u.
