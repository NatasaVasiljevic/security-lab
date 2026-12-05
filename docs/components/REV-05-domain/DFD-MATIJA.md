# DFD — Matijin doprinos u REV-05

**Autor** · Matija Brkušanin, PR101/2023, tim 4

**Obim** · Domenski modeli, pravila i PostgreSQL skladište revizija

Moj deo obuhvata statuse revizije, politiku objave po kursu, proveru hash-a i
verzije i čuvanje istorije odluka. Dijagram prati podatke od zahteva za odluku
do potvrde upisa u bazi. REV API i Access su timske zavisnosti koje obezbeđuju
proveren identitet i pravo za konkretnu radnju.

![DFD Matijinog dela REV-05 — domenska pravila, transakcija i PostgreSQL skladišta](diagrams/matija-dfd-overview.png)

[Otvori SVG za uvećavanje i uređivanje](diagrams/matija-dfd-overview.svg).

## Kako čitati prikaz

- Pravougaonik je spoljni akter, krugovi su procesi, a cilindri logička skladišta.
  Strelice prikazuju podatke i smer prenosa.
- Unutar serverske granice poverenja P1 proverava sesiju i pravo pristupa. P3
  učitava reviziju i politiku prema kursu sačuvanom uz reviziju. P2 dobija
  te podatke i primenjuje domenska pravila.
- D1, D2 i D3 su tabele u istoj PostgreSQL šemi `laboratories`.
  P3 potvrđuje promenu D2 i upis u D3 u jednoj transakciji.
- P1 odgovara ulazu na [Markovom dijagramu](../REV-05-use-cases/DFD-MARKO.md)
  i proveri prava na [Lukinom dijagramu](../REV-05-authorization/DATA-FLOW.md).

## Šta je moj deo

| Oblast | Doprinos i pravilo |
| --- | --- |
| Revizija i status (P2, D2) | `LabRevision` počinje u stanju `Draft` sa verzijom 1. Predaja vodi u `InReview`, vraćanje u `Draft`, odobrenje u `Published`, a povlačenje objavljene revizije u `Archived`. |
| Politika kursa (P2, D1) | `CoursePublishPolicy` čuva `RequiresIndependentApproval` za jedan kurs. Kad je vrednost `true`, autor sačuvan na reviziji ne može sam da je odobri. Nedostajuća politika zaustavlja odluku. |
| Integritet sadržaja (P2, D2) | `RevisionContentHash` računa SHA-256 nad bajtovima sadržaja. Hash koji je pregledalac poslao mora odgovarati sačuvanom hash-u. HTTP tok pri objavi dodatno validira sačuvanu definiciju i računa hash nad snapshot-om. |
| Konkurentne izmene (P2, P3) | Očekivana verzija poredi se sa `RowVersion`. Direktni store uslovno upisuje novu verziju samo dok je prethodna ista. Nula izmenjenih redova znači `ConcurrencyConflict`. |
| Istorija odluka (P3, D3) | `RevisionDecisionRecord` čuva reviziju, pregledaoca, odluku, vreme, hash i vrednost politike pri odluci. Ako upis istorije ne uspe, poništava se i promena revizije. |
| EF Core i migracije (D1–D3) | `LaboratoriesDbContext` mapira modele na `CoursePublishPolicies`, `LabRevisions` i `RevisionDecisions`. Migracije pripremaju tabele i ograničenja u bazi. |
| Rezultat upisa (P3) | `RevisionDecisionStore` vraća rezultat kao podatak. Domenska odbijanja razlikuje od tehničkog neuspeha baze i otkazivanja operacije, koje prevodi `PersistenceOperation.RunAsync`. |

## Granice ovog dijagrama

P3 prikazuje transakcionu odgovornost. Direktni ugovor `IRevisionDecisionStore`
ažurira status i istoriju. U HTTP toku `ReviewService` vodi svoju transakciju
nad istim domenskim modelima i tabelama i uključuje potvrdu operacije i Audit
zapis. Numerisanje objave, validacija definicije i Audit događaji detaljnije su
prikazani u timskim dijagramima iznad.

Razvojni seed popunjava D1 za dva demo kursa nakon migracija. Podešavanje
politike preko endpointa od strane vlasnika kursa vodi se kao otvoren deo
kartice #27. Ugovor, migracije i koraci demonstracije opisani su u
[REV-05 dokumentaciji](../REV-05.md).
