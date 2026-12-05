# REV-05 / IDN-05 — autorizacija i Audit integracija

**Autor:** Luka Kukić · GitHub [`kukicl03`](https://github.com/kukicl03) · Tim 4

**Obim:** eksplicitna prava nad revizijama i korištenje javnih Audit ugovora.

Ovaj dio povezuje provjeren identitet korisnika, pravo za konkretnu operaciju i
resurs te evidentiranje poslovnih i bezbjednosnih događaja. Administrator ili
saradnik ne dobija pravo odobravanja revizije samo na osnovu tehničke uloge.
Uspješna REV promjena i njen obavezni Audit zapis potvrđuju se u istoj transakciji.

## Dokumentacija

| Dokument | Sadržaj |
| --- | --- |
| [DFD i tokovi podataka](DATA-FLOW.md) | Aktuelni dijagram, granica povjerenja, skladišta i negativni tokovi. |
| [Status i odgovornosti](KT2-STATUS.md) | Implementirani dio, zajedničke integracije i preostale zavisnosti. |
| [Pokretanje i demonstracija](KT2-DEMO.md) | Priprema okruženja, komande za provjere i očekivani rezultati. |
| [Arhitekturne odluke](ADR-001.md) | Razlozi izbora prava, politike kursa i transakcionog Audita; istorijski zapis odluka. |
| [Result Pattern](RESULT-PATTERN.md) | Obrada neuspjeha, otkazivanje, kompatibilnost i design-time granica. |
| [AI usage — korištenje AI pomoći](AI-USAGE.md) | Alat, obim pomoći, provjere i odgovornost autora. |
| [Istorijski dokazi testiranja](TEST-EVIDENCE.md) | Rezultati vezani za navedene datume i commit-e. |

## Individualni doprinos i timske veze

| Oblast | Lukin doprinos | Povezani dio projekta |
| --- | --- | --- |
| REV prava | Politike, eksplicitna kursna prava, provjera resursa i zabrana automatskog approve prava. | Access ugovori i registar politika; REV API i domen. |
| Audit revizija | Priprema događaja za predaju, odobrenje i vraćanje, uz korištenje transakcionog ugovora. | Markov `ReviewService`, Matijina domenska pravila i Audit modul Tima 12. |
| Bezbjednosni Audit | Anonimni login throttle, ugovor otključavanja, mapiranje sačuvanog prelaza `account.locked` i provjere sadržaja. | Milanov Identity/lockout tok, Nemanjin limiter i Audit katalog/persistence. |
| Integracija i provjere | Identitet za REV rute, korištenje status reader-a, negativni testovi i dokumentacija. | Identity javni ugovori, Access i PostgreSQL adapteri. |

Relevantni zahtjevi su REV-05 i IDN-05, uz korištenje ACC-05 i Audit zahtjeva
AUD-01/AUD-02. Prikaz povezanog modula na DFD-u ne označava autorstvo njegovog
kompletnog koda. Status zajedničkih zadataka naveden je zasebno.

## Arhitektura i izvori podataka

Rute revizija koriste potvrđenu Identity sesiju. Serverski izvori određuju status
naloga, autora revizije, pripadnost kursu i politiku odobravanja. Tijelo zahtjeva,
proizvoljno zaglavlje ili skriveno dugme u browseru nisu dokaz ovlašćenja.

Produkcioni izvor kursnih prava je `PostgresRevisionCoursePermissionReader`,
koji čita `revision_security."CoursePermissions"`. Pravo određuju korisnik, kurs,
akcija, `IsActive` i opcioni `ExpiresAt`. Svaka provjera čita aktuelno stanje:
nedostajuće, opozvano ili isteklo pravo ne zamjenjuje se administrativnom ulogom.
Nedostupan autoritativni izvor ne omogućava rezervno odobravanje preko članstva.

U hostovima bez persistent reader-a postoji adapter javnog `IMembershipReader`
ugovora. To je zasebna registracija; nije rezervni izvor nakon odbijenog
persistent granta. Singleton politike ne zadržavaju scoped bazne servise.

| Akcija | Resurs | Dodatni uslov |
| --- | --- | --- |
| `revision.entry` | Bez konkretnog resursa | Aktivan, potvrđen identitet; ne zamjenjuje prava nad revizijom. |
| `revision.create` | Kurs iz pouzdano učitane laboratorije | Autor laboratorije, poznat i podudaran kurs, create pravo i postojeća politika kursa. |
| `revision.read` | Revizija | Read pravo za kurs učitan iz revizije. |
| `revision.mine` | Revizija | Korisnik je autor i ima mine pravo. |
| `revision.pending.reviews` | Revizija | Pravo za kurs konkretne revizije. |
| `revision.submit` | Revizija | Autor, submit i read prava. |
| `revision.approve` | Revizija | Approve i read prava; poštovanje politike nezavisnog odobravanja. |
| `revision.return` | Revizija | Return i read prava. |
| `account.unlock` | Sistemska akcija, `resource=null` | Administratorsko ovlašćenje; Identity servis provjerava ciljni nalog i zabranjuje samootključavanje. |

### Nezavisno odobravanje

| Politika kursa | Autor sa potrebnim pravima | Drugi korisnik sa potrebnim pravima |
| --- | --- | --- |
| `RequiresIndependentApproval=true` | Deny | Allow |
| `RequiresIndependentApproval=false` | Allow | Allow |
| Politika nedostaje | Deny | Deny |

Allow potvrđuje autorizaciju. Poslovni tok zasebno provjerava stanje, verziju,
hash i validnost sadržaja; dozvoljeno samoodobravanje ne nadoknađuje nedostajuća prava.

## Audit ugovori i ponašanje pri neuspjehu

| Tok | Događaj i kontekst | Garancija / granica |
| --- | --- | --- |
| Predaja, vraćanje i odobrenje | `revision.submitted`, `revision.returned`, `revision.approved`; potvrđeni akter i serverska korelacija. | Poslovna promjena, odluka, potvrda operacije i Audit upis dijele transakciju. |
| Odbijen pristup | `access.denied` kroz produkcioni `CentralAccessAuditWriter`. | Pristup ostaje odbijen i pri neuspješnom upisu, uz tehnički alarm. |
| Prekoračen login IP limit | `auth.login.throttled/Denied`; Anonymous akter, bez resursa naloga i detalja zahtjeva. | Odgovor ostaje 429 sa `Retry-After`; pokušaj Audita ima ograničen rok. |
| Prijava zaključanog naloga | `auth.login/Failure`, `reasonCode=account_locked`; Anonymous akter i potvrđeni nalog kao cilj. | Dokaz odbijene prijave, ne garantovan zapis trenutka nastanka blokade. |
| Uspješno administratorsko otključavanje | `account.unlocked/Success`; potvrđeni administrator i ciljni nalog. | Promjena i Audit upis potvrđuju se zajedno; obim password/MFA integracije prati status dokument. |
| Priprema zapisa nastanka blokade | `account.locked`; `AccountLockoutAuditMapper` koristi već sačuvane činjenice prelaza i Service kontekst. | Katalog, mapiranje i ponovljena isporuka imaju testove; runtime outbox i dispatcher su odvojena zavisnost. |

`Recorded` potvrđuje uspješan Audit upis unutar date transakcije; trajnost nastaje
zajedničkim commit-om. Bez uspješnog obaveznog upisa REV promjena se poništava i
vraća se `503 audit_unavailable`. Ponovljen uspješan zahtjev sa istim ključem vraća
sačuvanu potvrdu bez druge objave i drugog poslovnog događaja; prava se ponovo provjeravaju.

REV događaji nose serversko UTC vrijeme, kurs, ID revizije, autora, ID operacije i
content hash; odobrenje dodatno nosi ID laboratorije i broj objavljene verzije.
Komentar, snapshot, referentni odgovor, lozinka, cookie i token nisu Audit detalji.
Akter i korelacija uzimaju se iz provjerenog serverskog konteksta.

Host registruje `AddAudit` i `AddCentralAccessAudit`. Kompatibilni REV forwarder
nije dio produkcione registracije i ne dodaje se paralelno centralnom writer-u.
Audit modul ostaje vlasnik validacije i skladišta; potrošač koristi njegove javne ugovore.

## Konfiguracija, migracije i prava baze

Pripremu pokretanja opisuje [KT2-DEMO](KT2-DEMO.md), a zajedničke korake
[Development uputstvo](../../DEVELOPMENT.md#local-audit-database-required-by-identity-login).
Za transakcioni REV Audit poslovne tabele i Audit schema moraju biti u istoj
fizičkoj PostgreSQL bazi. `ConnectionStrings__Laboratories` i
`ConnectionStrings__Audit` ostaju odvojena podešavanja i registracije.

Migracioni i runtime kredencijali imaju odvojene uloge. Runtime za tabelu prava
koristi SELECT, a za Audit predviđena prava čitanja/upisa bez UPDATE, DELETE,
TRUNCATE ili DDL ovlašćenja. Migracije se izvršavaju eksplicitno odgovarajućim
migracionim nalogom; ova komponenta ne daje runtime-u dodatna prava radi pripreme.

[provision-permission.sql](provision-permission.sql) dodjeljuje jedno eksplicitno
pravo pomoću `user_id`, `course_id` i `action` psql parametara. Pokreće ga
administrator baze. Autor tipično dobija create/read/mine/submit, a pregledavač
read/pending.reviews/approve/return prava za konkretan kurs. `account.unlock` je
sistemsko Identity ovlašćenje i ne dodjeljuje se kursnom tabelom.

Stara laboratorija bez pouzdanog kursa ne dobija izmišljenu pripadnost: kreiranje
revizije se odbija dok vlasnici podataka ne pripreme odgovarajuću vezu.

## Kod i dokazi

| Odgovornost | Izvor |
| --- | --- |
| Prava i nezavisno odobravanje | [RevisionPermissions](../../../backend/Platform.Api/Security/RevisionAuthorization/RevisionPermissions.cs), [RevisionApprovalPolicy](../../../backend/Platform.Api/Security/RevisionAuthorization/RevisionApprovalPolicy.cs) |
| Priprema REV događaja | [RevisionAuditEventFactory](../../../backend/Platform.Api/Security/RevisionAuthorization/RevisionAuditEventFactory.cs) |
| Transakcioni poslovni tok | [ReviewService](../../../backend/Platform.Api/Modules/RevisionReviews/ReviewService.cs) |
| Audit odbijenog pristupa | [CentralAccessAuditWriter](../../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs) |
| Identity Audit i prelaz blokade | [IdentityAuditProducer](../../../backend/Platform.Identity/Services/Audit/IdentityAuditProducer.cs), [AccountLockoutAuditMapper](../../../backend/Platform.Identity/Services/Audit/AccountLockoutAuditMapper.cs) |
| Otključavanje | [UnlockAccount](../../../backend/Platform.Identity/Services/Accounts/UnlockAccount.cs) |
| Stvarni HTTP/PostgreSQL REV tok | [RevisionHttpWorkflowTests](../../../backend/Platform.Laboratories.IntegrationTests/RevisionHttpWorkflowTests.cs) |

Očekivani neuspjesi obrađuju se kroz rezultate. Detalji dozvoljenih tehničkih
izuzetaka, otkazivanja i preostale design-time provjere opisani su u
[Result Pattern dokumentu](RESULT-PATTERN.md); ovaj README ne tvrdi da je svaki
framework izuzetak uklonjen iz repozitorijuma.

AI pomoć pri implementaciji, provjerama i pisanju dokumentacije evidentirana je u
[AI-USAGE](AI-USAGE.md). Rezultati testova važe za konkretan commit i izvršavanje;
istorijski izvještaj nije potvrda prolaska današnjeg main-a.
