# LAB-01: domenski model laboratorije, KT2

**Tim:** 14. **Zaduzenje:** Visnja Maksimovic, LAB-01 domen i audit.

**Grana:** `feature/LAB-01-kt2-audit`. Stanje KT1 je u istoriji dokumenta; ovaj opis prati lokalni KT2 kod.

## Domenska pravila

`Laboratory` predstavlja trajni identitet, bez zavisnosti od HTTP-a, baze ili Audit-a.

| Podatak | Pravilo |
| --- | --- |
| `Id` | Server generise `Guid` pri novom kreiranju; samo getter. |
| `CourseId` | Obavezan, nepromenljiv kurs nove laboratorije. |
| `Title` | Obavezan, trimovan naslov, najvise 200 znakova; privatni setter koristi samo `Rename`. |
| `Status` | Nova laboratorija je `Draft`; `Rename` ne menja status. |
| `CreatedBy` | Neprazan, nepromenljiv `Guid`, iz serverskog identiteta. |
| `CreatedAt` | Nepromenljivo serversko vreme, normalizovano u UTC. |

`LabStatus` sadrzi `Draft` i `Archived`. Domen ne uvodi objavljivanje/arhiviranje niti proverava nalog ili clanstvo: to rade aplikacioni servis i IDN/ACC. Preimenovanje arhivirane laboratorije nije zabranjeno ovim modelom; nova pravila zivotnog ciklusa moraju biti zasebno usaglasena.

## Result obrazac

Javni konstruktor zamenjen je fabrikom. Kreiranje, rekonstrukcija i preimenovanje vracaju `LaboratoryResult`: uspeh ima `Laboratory`, neuspeh ima `LaboratoryError`. Ocekivana validacija ne koristi izuzetke.

```csharp
LaboratoryResult created = Laboratory.Create(courseId, title, authenticatedUserId, timeProvider);
if (created.IsSuccess)
{
    Laboratory laboratory = created.Laboratory;
    LaboratoryResult renamed = laboratory.Rename(newTitle);
    // Proveriti renamed.IsSuccess pre upisa kroz repozitorijum.
}
```

`authenticatedUserId` dolazi iz prethodno proverenog serverskog identiteta, a ne iz JSON tela. Klijent ne bira ID ni vreme. `TimeProvider.System` je podrazumevani sat; testovi mogu proslediti kontrolisani sat.

```csharp
LaboratoryResult restored = Laboratory.Rehydrate(
    storedId, storedCourseId, title, status, createdBy, createdAt);
```

`Rehydrate` koristi samo adapter skladista: ne generise novi ID i nije put za mapiranje klijentskog POST zahteva. Stari overload bez kursa postoji radi starih redova; takav model ima prazan kurs i serverske politike mu odbijaju pristup. Ne koristi se za novo kreiranje.

Greske su `EmptyId`, `EmptyCourseId`, `EmptyCreatorId`, `InvalidStatus`, `MissingCreationTime`, `EmptyTitle` i `TitleTooLong`. Neuspesni `Rename` ostavlja ceo objekat nepromenjen. Uspeh menja samo `Title`.

## Klasni dijagram

```mermaid
classDiagram
    class Laboratory {
        +Guid Id
        +Guid CourseId
        +string Title
        +LabStatus Status
        +Guid CreatedBy
        +DateTimeOffset CreatedAt
        +Create(courseId, title, createdBy, timeProvider)$ LaboratoryResult
        +Rehydrate(id, courseId, title, status, createdBy, createdAt)$ LaboratoryResult
        +Rename(title) LaboratoryResult
    }
    class LaboratoryResult {
        +bool IsSuccess
        +Laboratory Laboratory
        +LaboratoryError Error
    }
    class LabStatus {
        <<enumeration>>
        Draft
        Archived
    }
    Laboratory --> LabStatus
    Laboratory ..> LaboratoryResult
    LaboratoryResult --> Laboratory
```

Svi trajni podaci imaju samo getter. `LaboratoryResult` modelira dva ishoda: `Laboratory` je prisutan samo pri uspehu, `Error` samo pri neuspehu.

## DFD i granica poverenja

```mermaid
flowchart LR
    C["Klijent: nepouzdan naslov i izbor kursa"] --> API
    subgraph S["Server: granica poverenja"]
        API["Provera identiteta i prava"] -->|"provereni autor i kurs"| SERVICE["LaboratoryService"]
        SERVICE --> DOMAIN["Create / Rename: validacija"]
        DOMAIN -->|"uspeh"| LAB["Isti trajni ID; nepromenljivi podaci o nastanku"]
        DOMAIN -->|"neuspeh"| ERROR["LaboratoryError; stanje ostaje isto"]
        ERROR --> SERVICE
        LAB --> STORE[("ILaboratoryRepository: sacuvaj")]
        STORE -->|"sacuvani podaci kroz Rehydrate"| DOMAIN
        SERVICE --> AUD["ILaboratoryMutationAudit: ishod bez teksta"]
        AUD --> WRITER["IAuditWriter: akter, UTC vreme, korelacija"]
    end
    SERVICE -->|"kontrolisani HTTP odgovor"| C
```

LAB-01 je povezan sa servisom i skladistem, ali prelazak sa razvojnog identiteta na pravu sesiju ostaje Natasina integracija. Detalji celog toka, ruta i ogranicenja su u [zajednickom dokumentu](LAB-01-LAB-07.md).

## Granice prema kolegama

- Predragov API koristi `Create`/`Rename` i njihove rezultate; URL i JSON ugovor ostaju isti. HTTP mapiranje i prava nisu deo domena.
- Gocino skladiste cuva isti ID, kurs, status, autora i UTC vreme; rekonstrukcija proverava `LaboratoryResult`. Ugovor repozitorijuma nije promenjen. Njegovo citanje jos nema poseban status za neispravan sacuvani red; PostgreSQL adapter ga prijavljuje kontrolisanom dijagnostikom bez sadrzaja reda.
- Revizije i prevodi referenciraju isti ID laboratorije; broj i snapshot objavljene revizije ostaju u REV-u. Domen ne cuva evaluator ili prevode.
- Naslov LAB-01 ima limit 200, a pojedini modeli sadrzaja imaju druga ogranicenja; ne kopira se automatski izmedju modela. Ova izmena ne menja pravila Authoring-a.

## Testovi i demonstracija

```powershell
dotnet test backend/Laboratories.Tests/Laboratories.Tests.csproj --configuration Release --filter "FullyQualifiedName~LaboratoryTests|FullyQualifiedName~LaboratoryServiceTests|FullyQualifiedName~LaboratoryMutationAuditTests"
```

`LaboratoryTests` proverava serverski ID i vreme, validaciju pri kreiranju/rekonstrukciji, granicnu duzinu i uspeh/neuspeh promene naslova uz ocuvanje ID-a, kursa, statusa, autora i vremena. Servisni testovi dopunjuju cuvanje i ishode audit-a. Rezultati lokalnih provera nisu GitHub CI status.

Za demonstraciju pokazati uspeh `Create`, `Rename` sa istim trajnim podacima, pa odbijen prazan/predug naslov i nepromenjeno prethodno stanje. Za audit pokazati odvojeno test trusted konteksta i ishode bez naslova; kompletna demonstracija sa prijavom zavisi od LAB-01 IDN integracije.
