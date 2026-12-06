# ADR-004: Očekivane greške su rezultat sa kodom, a ne izuzetak

Datum: 2026-12-05. Status: prihvaćeno, na `main` (#417, #443, #457, #464, #473, #486, #487).

## Kontekst

Issue #323 zabranjuje izuzetke u kodu projekta: svaka očekivana greška mora da se vrati kao rezultat. Modul je ranije bacao izuzetke iz domena (neispravan sadržaj ili ključ), iz audit mapiranja (nepoznata radnja), iz objave (nepoznato stanje) i iz skladišta (oštećen red). Izuzetak sakriva put greške: pozivalac ne vidi da operacija može da ne uspe, a neuhvaćen izuzetak daje `500` umesto jasnog odgovora.

Pojašnjenje asistenta, kako su ga primenili REV i AUT-01 (`docs/components/REV-05-authorization/RESULT-PATTERN.md`): očekivane greške idu kroz rezultat; tehnički izuzetak zavisnosti (EF, Npgsql, HTTP) sme da se uhvati samo na granici modula i pretvori u rezultat; otkazivanje pozivaoca se propagira. Svaki tim ima sopstveni tip rezultata.

## Odluka

1. Modul ima sopstveni tip `LabVisibilityResult<T>` / `LabVisibilityResult`: zatvoreni `Success` i `Failure(code)`, sa `Match`, `Bind`, `Map` i `Collect`, po uzoru na `AuthoringResult` (AUT-01/AUT-06). Konstruktor je privatan, pa drugi slučajevi ne postoje.
2. Svi kodovi su konstante u `LabVisibilityErrorCodes`. Kod nikad ne sadrži tekst iz zahteva, odgovor ni poruku izuzetka. Postojeći HTTP kodovi (`key.*`) su iste vrednosti, pa se ugovor ne menja.
3. Domen (`LabPublicContent.Create`, `EvaluatorKey.Create`) vraća rezultat. `IEvaluatorKeyStore.SaveAsync` vraća rezultat (`lab.state_changed` za T27).
4. Granice modula: tehnička greška zavisnosti hvata se samo tu i postaje rezultat. Otkazivanje pozivaoca se propagira (`throw;`).
    - **Baza, čitanje** (`EfLabPublicContentReader.GetAsync`, `EfEvaluatorKeyStore.GetAsync`): nedostupna baza (`DbException`, `DbUpdateException`, `TimeoutException`) i oštećen red daju `null` sa alarmom bez sadržaja, pa korisnik dobija `404` kao za nepostojeću laboratoriju, a ocenjivanje nema ključ (fail-closed).
    - **Baza, upis ključa** (`EfEvaluatorKeyStore.SaveAsync`): ista greška posle uspešne autorizacije daje `Failure(storage.unavailable)`. Greška pre potvrde transakcije je poništava i stari ključ ostaje; ako veza pukne tokom `CommitAsync`, ishod je nepoznat (baza je možda potvrdila upis), pa i audit Failure tada može da ne odgovara stvarnom stanju. Klijent u oba slučaja dobija `503` i ponavlja upis, što je bezbedno jer upis uvek zamenjuje ceo ključ. Use case vraća ishod `Unavailable`, API `503` sa `{ "code": "storage_unavailable" }` i `no-store`, bez poruke izuzetka, a audit dobija ishod Failure (`unavailable`).
    - **Baza u politici:** greška baze u politici pristupa hvata odluka tima 3 (`DefaultDenyAccessDecision`) i daje odbijanje, pa `404`.
    - **AUD** u audit adapteru → `audit.unavailable` + alarm; **ACC-02** u članstvu → `membership.unavailable` → `None` (fail-closed).
5. Ugovori koje koriste drugi moduli ostaju isti (`ICourseMembership.GetRoleAsync`, `ILabPublicContentReader.GetAsync`, `ILabVisibilityAudit.WriteAsync`); jasan ishod daju dodatne metode (`GetMembershipAsync`, `RecordAsync`).
6. Rezultat use case-a se u HTTP odgovor prevodi na jednom mestu (`LabVisibilityHttpMapper`); nepoznat kod se ne šalje klijentu.

## Razmotrene alternative

- **Zajednički tip rezultata za ceo projekat:** ne postoji; svaki tim ima svoj tip, a asistent je dozvolio da se koristi oblik koji su drugi timovi već uveli.
- **Direktno korišćenje tuđeg tipa (`AccessResult`, `AuthoringResult`):** odbačeno; `AccessResult` nosi samo Access kodove, a `AuthoringResult` bi uveo zavisnost od domena drugog tima.
- **Promena ugovora koje koriste drugi moduli:** odbačeno; promena `ICourseMembership` bi pokvarila Laboratories, Competencies, LabLocalization i Prerequisites.

## Posledice

- Skladišta bez HTTP rute (`EfLabPublicationStateStore`, `EfEvaluatorKeyCoverage`, koje koristi samo `ApplyLabPublication`) ne hvataju grešku baze; njihov poziv dolazi od budućeg adaptera objave (#418), koji je granica za taj tok.

- U modulu nema `throw` osim propagacije otkazivanja; to se proverava pretragom koda.
- Testovi drugih timova koji prave našu laboratoriju koriste test helper (`TestLabs`), jer `Create` vraća rezultat (#457).
- Nema asinhronih pomoćnih metoda (`BindAsync`); skladišta koriste `Match`.

## Dokaz

`LabVisibilityResultTests` (neuspeh se prenosi bez poziva sledećeg koraka, kodovi jedinstveni, `key.*` vrednosti nepromenjene), `LabVisibilityHttpMapperTests` (svaki ishod i skrivanje nepoznatog koda), `LabVisibilityDomainTests` (`CreateLab_*`, `CreateKey_*`), `SaveEvaluatorKeyStateRaceTests`, `LabVisibilityPersistenceTests` (`EfReader_InvalidContentInDatabase_ReturnsNullAndRaisesAlarm`), `LabVisibilityStorageFailureTests` (nedostupna baza: čitanje `null`, upis `storage.unavailable`, API `503` sa auditom i nepromenjenim ključem), `LabVisibilityPostgresTests.Store_FailedSave_ReturnsStorageUnavailable_RollsBackAndKeepsOldKey`, `LabVisibilityDurableAuditTests` (`RecordAsync_*`), `AccCourseMembershipTests` (`GetMembershipAsync_*`).
