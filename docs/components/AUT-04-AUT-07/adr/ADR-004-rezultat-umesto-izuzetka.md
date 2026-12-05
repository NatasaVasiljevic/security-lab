# ADR-004: Očekivane greške su rezultat sa kodom, a ne izuzetak

Datum: 2026-12-05. Status: prihvaćeno, na `main` (#417, #443, #457, #464, #473, #486, #487).

## Kontekst

Issue #323 zabranjuje izuzetke u kodu projekta: svaka očekivana greška mora da se vrati kao rezultat. Modul je ranije bacao izuzetke iz domena (neispravan sadržaj ili ključ), iz audit mapiranja (nepoznata radnja), iz objave (nepoznato stanje) i iz skladišta (oštećen red). Izuzetak sakriva put greške: pozivalac ne vidi da operacija može da ne uspe, a neuhvaćen izuzetak daje `500` umesto jasnog odgovora.

Pojašnjenje asistenta, kako su ga primenili REV i AUT-01 (`docs/components/REV-05-authorization/RESULT-PATTERN.md`): očekivane greške idu kroz rezultat; tehnički izuzetak zavisnosti (EF, Npgsql, HTTP) sme da se uhvati samo na granici modula i pretvori u rezultat; otkazivanje pozivaoca se propagira. Svaki tim ima sopstveni tip rezultata.

## Odluka

1. Modul ima sopstveni tip `LabVisibilityResult<T>` / `LabVisibilityResult`: zatvoreni `Success` i `Failure(code)`, sa `Match`, `Bind`, `Map` i `Collect`, po uzoru na `AuthoringResult` (AUT-01/AUT-06). Konstruktor je privatan, pa drugi slučajevi ne postoje.
2. Svi kodovi su konstante u `LabVisibilityErrorCodes`. Kod nikad ne sadrži tekst iz zahteva, odgovor ni poruku izuzetka. Postojeći HTTP kodovi (`key.*`) su iste vrednosti, pa se ugovor ne menja.
3. Domen (`LabPublicContent.Create`, `EvaluatorKey.Create`) vraća rezultat. `IEvaluatorKeyStore.SaveAsync` vraća rezultat (`lab.state_changed` za T27).
4. Granice modula: greška baze u skladištima, AUD-a u audit adapteru i ACC-02 u članstvu hvata se samo tu i postaje rezultat, `null` sa alarmom ili `None` (fail-closed). Otkazivanje pozivaoca se propagira (`throw;` u `AccCourseMembership`).
5. Ugovori koje koriste drugi moduli ostaju isti (`ICourseMembership.GetRoleAsync`, `ILabPublicContentReader.GetAsync`, `ILabVisibilityAudit.WriteAsync`); jasan ishod daju dodatne metode (`GetMembershipAsync`, `RecordAsync`).
6. Rezultat use case-a se u HTTP odgovor prevodi na jednom mestu (`LabVisibilityHttpMapper`); nepoznat kod se ne šalje klijentu.

## Razmotrene alternative

- **Zajednički tip rezultata za ceo projekat:** ne postoji; svaki tim ima svoj tip, a asistent je dozvolio da se koristi oblik koji su drugi timovi već uveli.
- **Direktno korišćenje tuđeg tipa (`AccessResult`, `AuthoringResult`):** odbačeno; `AccessResult` nosi samo Access kodove, a `AuthoringResult` bi uveo zavisnost od domena drugog tima.
- **Promena ugovora koje koriste drugi moduli:** odbačeno; promena `ICourseMembership` bi pokvarila Laboratories, Competencies, LabLocalization i Prerequisites.

## Posledice

- U modulu nema `throw` osim propagacije otkazivanja; to se proverava pretragom koda.
- Testovi drugih timova koji prave našu laboratoriju koriste test helper (`TestLabs`), jer `Create` vraća rezultat (#457).
- Nema asinhronih pomoćnih metoda (`BindAsync`); skladišta koriste `Match`.

## Dokaz

`LabVisibilityResultTests` (neuspeh se prenosi bez poziva sledećeg koraka, kodovi jedinstveni, `key.*` vrednosti nepromenjene), `LabVisibilityHttpMapperTests` (svaki ishod i skrivanje nepoznatog koda), `LabVisibilityDomainTests` (`CreateLab_*`, `CreateKey_*`), `SaveEvaluatorKeyStateRaceTests`, `LabVisibilityPersistenceTests` (`EfReader_InvalidContentInDatabase_ReturnsNullAndRaisesAlarm`), `LabVisibilityDurableAuditTests` (`RecordAsync_*`), `AccCourseMembershipTests` (`GetMembershipAsync_*`).
