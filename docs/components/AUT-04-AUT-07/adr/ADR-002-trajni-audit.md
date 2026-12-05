# ADR-002: Trajni audit preko `ITrustedAuditWriter`, sa fiksnim kodovima i sopstvenim rokom

Datum: 2026-11-24, dopunjeno 2026-12-05. Status: prihvaćeno, na `main` (#226, #274, #464).

## Kontekst

Čitanje i upis ključa, pregled nacrta, odbijanja i promene stanja objave su bezbednosno značajne radnje (AUD-01). Zapis ne sme da nosi odgovore (AUD-03) i mora da ima pouzdanog aktera. Skladište audita pripada timu 12 i deli bazu sa drugim modulima, pa njegov ispad ili zastoj ne sme da zaustavi ili promeni našu odluku.

## Odluka

1. Modul upisuje događaj `lab.visibility.accessed` kroz `ITrustedAuditWriter` (adapter `AuditWriterLabVisibilityAudit`), a ne u sopstvenu tabelu.
2. **Fiksni kodovi:** ishod iz koda se mapira po tabeli poznatih ishoda (`forbidden`, `unauthenticated`, `lab_published`, `not_found`, `invalid`, `key_incomplete`, `invalid_transition`, `state_changed`). Sve ostalo postaje `unknown_outcome`. Tekst ishoda se nikad ne kopira u zapis, jer oblik stringa ne garantuje da u njemu nema poverljivog podatka.
3. **Lista radnji:** u audit idu samo radnje iz `LabVisibilityActions.Audited`. Nepoznata radnja se ne upisuje, a alarm ne ispisuje njen tekst.
4. **Akter iz sesije:** korisnik je `User`, evaluator i sinhronizacija objave su `Service` sa fiksnim servisnim ID-jem, nepoznat subjekat je `Anonymous`. ID iz zahteva se nikad ne koristi.
5. **Kurs iz pouzdanog izvora:** `LabPublicContent.CourseId`, isti kurs po kom se proverava članstvo; za nepoznatu laboratoriju kurs ostaje prazan.
6. **Sopstveni rok od 1 s**, nezavisan od klijenta, za čitanje kursa i upis. Na istek, izuzetak ili odbijen zapis: odluka ostaje ista, diže se alarm `LabVisibilityAuditLost` bez sadržaja. Otkazan klijentski zahtev ne gubi zapis.
7. **Obim:** uspešan `lab.student.view` ide samo u aplikacioni log; sva odbijanja, greške, pregled, ključ i objava idu u trajni audit.
8. **Upis ključa ne zavisi od audita:** kada audit nije dostupan, sačuvan ključ ostaje sačuvan, a gubitak zapisa otkriva alarm. Pozivaoci (`ILabVisibilityAudit.WriteAsync`) ne menjaju ishod svoje radnje zbog audita; jasan ishod upisa (`Ok` ili `audit.unavailable` / `audit.unknown_action`) daje `AuditWriterLabVisibilityAudit.RecordAsync` (#323, #464).

Odluke 2, 5, 6 i 7 su dogovorene sa timom 12 kroz review #226.

## Razmotrene alternative

- **Sopstvena audit tabela modula:** odbačeno; AUD je zajednički izvor istine i pregleda za nastavnika (AUD-06).
- **Prekid zahteva kad audit ne uspe:** odbačeno za čitanje i odbijanja. Za upis ključa bi značilo da upis i audit moraju biti u istoj transakciji, a audit je u bazi drugog modula (tim 12); to bi tražilo outbox ili zajedničku transakciju, što nije u obimu projekta. Zato je izabrana odluka 8, uz alarm.
- **Prosleđivanje teksta ishoda koji prođe regex:** odbačeno po review-u tima 12.

## Posledice

- Zapis se može izgubiti ako AUD ne radi; alarm ga otkriva, ali ne sprečava (T9). Isto važi i za upis ključa (odluka 8).
- Prvi upis posle pokretanja, dok se veza ka bazi audita tek otvara, može da pređe rok od 1 s i završi kao alarm.
- Nove radnje modula moraju da se dodaju u `Audited` i u CONTRACTS.md.

## Dokaz

`LabVisibilityDurableAuditTests` (mapiranje, lista radnji, writer koji visi, otkazan klijent, kurs, obim; ishodi `RecordAsync_*` i `AuditFailure_DoesNotThrowToCaller`) i `LabVisibilityAuditPostgresTests` (stvarni tok do PostgreSQL-a). Pretnje T7–T9 u [modelu pretnji](../threat-model.md).
