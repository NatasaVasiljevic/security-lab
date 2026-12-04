# AUT-04 — Upis evaluatorskog ključa za nacrt

Tim 6 · KT2-05 · Vladimir Gajić

## Arhitektura

`SaveEvaluatorKey` obrađuje zahtev za upis ključa. Identitet korisnika dobija iz serverskog konteksta. Pre obrade odgovora traži odluku `IAccessDecision` za radnju `lab.key.write` nad konkretnom laboratorijom.

`EvaluatorKeyWritePolicy` učitava laboratoriju i koristi njen `CourseId` da proveri članstvo. Upis je dozvoljen aktivnom nastavniku tog kursa kada i lokalni zapis i izvor objave pokazuju stanje `Draft`. Centralni servis pristupa proverava stanje naloga.

Ako je upis odbijen, samo nastavnik sa pravom pregleda može dobiti ishod `Published` za objavljenu ili arhiviranu laboratoriju. Student i nastavnik drugog kursa dobijaju `NotFound`. Zahtev bez identiteta dobija `Unauthenticated`.

## Tok podataka

```mermaid
flowchart TD
    A["Browser nastavnika"] -->|"ID laboratorije i odgovori"| B["HTTP kontroler"]
    B -->|"Komanda i identitet iz sesije"| C["SaveEvaluatorKey"]
    C -->|"lab.key.write"| D["IAccessDecision i politika"]
    D --> E["Javni sadržaj, članstvo i stanje objave"]
    C -->|"Validiran ključ"| F["IEvaluatorKeyStore"]
    C -->|"Radnja, labId, akter, ishod i correlationId"| G["ILabVisibilityAudit"]
    C -->|"Ishod i eventualni kod greške"| B
```

Granica poverenja je između browsera i servera. Server određuje identitet, kurs i dozvolu. Posle uspešne validacije servis prosleđuje ključ skladištu. Rezultat operacije i audit događaj ne sadrže tekst odgovora.

## Validacija i čuvanje

Svaki zadatak mora imati tačno jedan odgovor. Nepoznat zadatak, duplikat, izostavljen odgovor, prazan tekst ili predugačak odgovor daju `Invalid` sa odgovarajućim kodom iz `SaveEvaluatorKeyErrors`. Implementacija prihvata najviše 4096 UTF-16 kodnih jedinica po odgovoru. Validacija se završava pre poziva `SaveAsync`, tako da neispravan zahtev čuva prethodni ključ.

## Pokretanje testova

Iz korena repozitorijuma, uz .NET 10 SDK:

```powershell
dotnet test .\backend\Platform.Tests\Platform.Tests.csproj --filter "FullyQualifiedName~LabVisibility"
```

Lokalni rezultat na grani `feature/AUT-04-evaluator-key-write` je 115 uspešnih, 0 neuspešnih i 0 preskočenih testova.

Za demonstraciju T11 pokrenuti samo:

```powershell
dotnet test .\backend\Platform.Tests\Platform.Tests.csproj --filter "FullyQualifiedName~SaveEvaluatorKey_AfterPublication_PreservesOriginalKey"
```

Test prvo čuva ključ A dok je laboratorija nacrt. Posle promene stanja na `Published`, nastavnik pokušava da sačuva ključ B. Očekivani ishod je `Published`, a ponovnim čitanjem skladišta proverava se da je ključ A očuvan.

## Pokrivenost i preostalo ograničenje

Testovi pokrivaju uspešan upis nastavnika kursa, odbijanje studenta i nastavnika drugog kursa, blokiran nalog, objavu i arhiviranje, pet grešaka validacije i audit svih pet ishoda. Audit test proverava događaj koji servis predaje interfejsu `ILabVisibilityAudit`.

**T27 (Antonić, uz Gajića):** `IEvaluatorKeyStore.SaveAsync` vraća `LabVisibilityResult` (#323). `EfEvaluatorKeyStore` u istoj transakciji zaključava red laboratorije (`SELECT state … FOR UPDATE`), ponovo proverava da je laboratorija `Draft` i tek onda menja ključ. Objava (`EfLabPublicationStateStore`) menja isti red uslovnim `UPDATE … WHERE state = očekivano`, pa jedna operacija čeka drugu. Ako upis posle čekanja vidi `Published`, vraća `Failure(lab.state_changed)`, ključ ostaje stari, a `SaveEvaluatorKey` to prevodi u `Published` (HTTP `409`, isto kao za objavljenu laboratoriju). Ako laboratorija ne postoji, vraća se `lab.not_found`, odnosno `404`.

`InMemoryEvaluatorKeyStore` ne zna stanje laboratorije i nema garanciju za istovremenu objavu i upis (opcija (b) iz plana tima). Koristi se samo u testovima i bez baze; dokaz za T27 su PostgreSQL testovi. Tehničke greške baze (Npgsql, EF) se ne pretvaraju u novi HTTP ishod i završavaju kao `500`, kao i do sada.

[KT2 ugovor](../../contracts/LabVisibility-KT2.md) · [Model pretnji](threat-model.md)
