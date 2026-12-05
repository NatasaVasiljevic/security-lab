# DFD - Lukin dio REV-05 / IDN-05

Autor: Luka Kukić. Obim: eksplicitna prava pristupa i koriscenje Audit ugovora.
Pregledano 30.11.2026. prema implementaciji na osnovi main `e7903aed`.
Result Pattern dopuna iz PR-a #324 ne mijenja ove tokove podataka.

Ovo je pojednostavljeni DFD za demonstraciju individualnog doprinosa. Poslovni
REV tok, provjera lozinke, lockout algoritam i limiter prikazani su kao zavisnosti
drugih clanova tima. Ovo je jedini vazeci DFD Lukinog dijela u ovoj komponenti.
Detaljna pravila i negativni tokovi objasnjeni su ispod dijagrama, a pregled
komponente je u [README-u](README.md). Kriterijumi za komponentni DFD opisani su
u [platformskom pregledu](../../DATA_FLOW.md).

## Sesije, REV operacije i Audit prijave

Spoljni akteri su izvan isprekidane serverske granice. Krugovi predstavljaju
procese, cilindri logicka skladista, a strelice imenovane tokove podataka.
Jedno logicko skladiste ne znaci obavezno jednu fizicku bazu.

Vizuelna dorada 3.12.2026: granica je svjetlija, a REV i login su rasporedjeni u
odvojene vodoravne prikaze iste serverske granice. P4 i D4 su ponovljeni simboli
istog Audit procesa i skladista, radi izbjegavanja ukrstanja. Svi prethodni tokovi
ostaju prikazani. Predlozeni outbox za nastanak blokade nije prikazan kao zavrsen.

![DFD - REV, login i Audit sa jasno oznacenim vezama](diagrams/luka-dfd-overview.png)

[Vektorska verzija za uvecavanje](diagrams/luka-dfd-overview.svg).

<details>
<summary>Mermaid izvor za uredjivanje dijagrama</summary>

```mermaid
%%{init: {"theme": "base", "themeVariables": {"background": "#ffffff", "primaryTextColor": "#111827", "lineColor": "#334155", "edgeLabelBackground": "#ffffff", "clusterBkg": "#ffffff", "clusterBorder": "#cbd5e1"}}}%%
flowchart LR
  E1["Autor / pregledavac"]
  E2["Korisnik"]

  subgraph SERVER["Serverska granica povjerenja"]
    P1(("Provjera sesije<br/>i eksplicitnih prava"))
    P2(("REV tok:<br/>predaj, odobri, vrati"))
    P3(("Login i ogranicenje<br/>pokusaja"))
    P4(("Audit:<br/>priprema i upis"))
    D1[("Sesije i prava pristupa")]
    D2[("Laboratorije i revizije")]
    D3[("Nalozi i blokade")]
    D4[("Audit zapisi")]

    D1 -->|"Validirana sesija i vazeca prava"| P1
    P1 -->|"Potvrdjen ulazni kontekst"| P2
    P2 -->|"Zahtjev za provjeru operacije"| P1
    P1 -->|"Allow / Deny za operaciju"| P2
    D2 -->|"Revizija i politika kursa"| P2
    P2 -->|"Promjena stanja revizije"| D2
    P1 -->|"Odbijena akcija i serverska korelacija"| P4
    P2 -->|"Predaja, odobrenje ili vracanje"| P4
    P4 -->|"Rezultat transakcionog upisa"| P2
    D3 -->|"Stanje naloga i blokade"| P3
    P3 -->|"Brojac pokusaja i rok blokade"| D3
    P3 -->|"Odbijen login ili prekoracen IP limit"| P4
    P4 -->|"Validiran Audit dogadjaj"| D4
    D4 -->|"Potvrda ili neuspjeh upisa"| P4
  end

  E1 -->|"Zahtjev i session cookie"| P1
  P1 -->|"Odbijen ulazni zahtjev"| E1
  P2 -->|"Rezultat operacije ili odbijanje"| E1
  E2 -->|"Podaci za prijavu"| P3
  P3 -->|"Rezultat prijave ili 429 + Retry-After"| E2

  classDef actor fill:#ffffff,stroke:#334155,color:#111827,stroke-width:2px;
  classDef process fill:#e0f2fe,stroke:#075985,color:#111827,stroke-width:2px;
  classDef store fill:#f1f5f9,stroke:#475569,color:#111827,stroke-width:2px;
  class E1,E2 actor;
  class P1,P2,P3,P4 process;
  class D1,D2,D3,D4 store;
  linkStyle default stroke:black,stroke-width:3px;
  style SERVER fill:#ffffff,stroke:#cbd5e1,stroke-width:1.5px,stroke-dasharray:6 4
```

</details>

### Pravila koja dijagram podrazumijeva

- Pravo za konkretnu REV operaciju provjerava se prema kursu i resursu. Uloga
  administratora ili saradnika sama ne daje pravo odobravanja. Nezavisnost autora
  i pregledavca zavisi od politike kursa, uz obavezna eksplicitna prava.
- Sesija, pripadnost revizije kursu i politika ucitavaju se iz pouzdanih serverskih
  izvora. Klijent ih ne moze potvrditi samim sadrzajem zahtjeva.
- `revision.submitted`, `revision.approved` i `revision.returned` nose ID verzije
  revizije i podatke operacije. Poslovna promjena i Audit dogadjaj koriste istu
  transakciju; bez `Recorded` nema commit-a. Ponovljen isti zahtjev ne pravi
  novu objavu niti drugi poslovni Audit dogadjaj.
- Odbijen pristup prolazi kroz produkcioni `CentralAccessAuditWriter`. Odluka
  ostaje Deny i kada upis audita ne uspije; tada se prijavljuje tehnicki alarm.
- IP limiter odbija zahtjev prije provjere lozinke. `auth.login.throttled/Denied`
  ima Anonymous aktera i serversku korelaciju, bez naloga i detalja zahtjeva.
  Neuspjeh audita ne mijenja vec nastali odgovor 429.
- Prijava zakljucanog naloga daje `auth.login/Failure` sa razlogom
  `account_locked`: akter je Anonymous, a potvrdeni nalog je cilj. To nije poseban,
  garantovan Audit zapis trenutka nastanka blokade.

## Detalji REV provjera i negativnih tokova

Opis ispod razradjuje procese i logicka skladista iz novog prikaza; ne uvodi
dodatni dijagram niti drugu verziju oznaka.

Ulazna provjera obuhvata `CorrelationMiddleware`, `RevisionSessionSubjectProvider`, javne
Identity ugovore i ulaznu provjeru Access middleware-a. Nakon `revision.entry`
provjere `SessionCheckMiddleware` ponovo validira sesiju prije endpointa.
`revision.entry` zahtijeva aktivan identitet; ne daje prava nad revizijom.
Njegovo odbijanje takodje prolazi kroz centralni Audit tok odbijanja, prije poslovnog handlera.

Provjera prava obuhvata `RevisionActionPolicy`, `RevisionApprovalPolicy`, `RevisionPermissions`
i serverske citace resursa i dozvola. Katalog i registar politika su serverska
konfiguracija u memoriji, a ne korisnicki ulaz. Nepoznata akcija ili akcija bez
politike daje Deny. Skladiste eksplicitnih prava je autoritativni izvor u produkcionoj registraciji:
opozvano ili isteklo pravo ne aktivira rezervno odobravanje preko uloge.

REV poslovni tok je zavisnost iz poslovnog REV-05 modula. Pojednostavljen prikaz izostavlja
unutrasnjost validacije i izvor publikacionog snapshot-a (`IPublicationSource`).
Transakcijska veza REV procesa i Audit procesa prikazuje `submit`, `approve` i `return`; kreiranje
drafta i citanje koriste svoje provjere, ali ne proizvode te poslovne dogadjaje.
Njihove provjere ostaju obavezne: odluka Allow nije dokaz da su stanje, hash,
verzija ili sadrzaj pogodni za objavu. Revizije, poslovne odluke i Audit zapisi moraju biti u istoj fizickoj
PostgreSQL bazi za prikazani transakcijski tok. Identity skladiste moze koristiti zasebnu Identity
konekciju. Skladiste eksplicitnih prava se u trenutnoj registraciji povezuje preko Laboratories konekcije.

### Pravila i podaci po akciji

| Akcija | Serverski izvor i provjera |
|---|---|
| `revision.create` | Kurs je ucitan iz LAB skladista. Provjeravaju se autor laboratorije, poznata i podudarna pripadnost kursu, eksplicitno create pravo i politika kursa. |
| `revision.read` | Kurs se ucitava iz revizije; potrebno je read pravo. |
| `revision.mine` | Korisnik mora biti autor i imati mine pravo. |
| `revision.pending.reviews` | Provjera prava za kurs svake vracene revizije. |
| `revision.submit` | Autor revizije, submit pravo i zasebno read pravo. |
| `revision.approve` | Approve i read prava; autor se odbija kada `RequiresIndependentApproval=true`. Nedostajuca politika daje Deny. |
| `revision.return` | Return i zasebno read pravo. |

Globalna administratorska ili saradnicka uloga sama ne daje kursna prava.
Kada je `RequiresIndependentApproval=false`, autor sa svim potrebnim pravima moze
odobriti svoju reviziju; i dalje vaze sve poslovne provjere.

### Audit, negativni tokovi i osjetljivi podaci

| Slucaj | Tok i rezultat |
|---|---|
| Nema sesije, sesija je opozvana / istekla, nalog nije aktivan | Ulazna provjera odbija entry prije handlera; centralni Audit tok odbijanja pokusava trajni upis `access.denied`. Za nepotvrdjen identitet akter je Anonymous bez korisnickog ID-ja. |
| Nema prava, drugi kurs ili zabranjeno samoodobravanje | Provjera prava vraca Deny; nema poslovne mutacije. Centralni Audit tok odbijanja upisuje poznatu odbijenu akciju. HTTP status zavisi od rute: mutacije vracaju 403, pojedinacno citanje skriva resurs sa 404. |
| Politika odbije / provjera politike ne uspije | Audit razlikuje `policy_denied` i `policy_error`. Centralni mapper izostavlja nevalidne action/policy vrijednosti. Nepoznate akcije ostaju odbijene i centralni tok obradjuje odbijanje. |
| Audit odbijenog pristupa nije dostupan | Pristup ostaje odbijen i prijavljuje se tehnicki alarm. Engine i middleware ogranicavaju pokusaj zasebnim AuditTimeout rokom, bez vezivanja za prekid klijenta. To nije garantovana isporuka pri kvaru. |
| Audit uspjesne mutacije nije potvrdjen | REV poslovni tok ne izvrsava commit: stanje, odluka i potvrda operacije se ponistavaju; odgovor je `503 audit_unavailable`. |
| Ponovljen isti idempotentni zahtjev | Dozvole se ponovo provjeravaju; vraca se sacuvana potvrda bez druge objave i drugog poslovnog audit dogadjaja. |

Audit sadrzi serversko UTC vrijeme, aktera, tip dogadjaja, ishod i serversku
korelaciju. Uspjesni revizijski dogadjaji sadrze kurs, ID revizije, `authorId`,
`operationId` i `contentHash`; odobravanje dodaje `laboratoryId` i `revisionNumber`.
`operationId` je i EventId. Odbijanje sadrzi akciju i kod razloga, uz identifikator
i verziju politike kada su dostupni i validni.

Cookie, token, lozinka, puni snapshot, studentski / referentni odgovor i slobodni
komentar ne ulaze u ove audit detalje. Komentar i snapshot mogu biti poslovni
podaci u poslovnom skladistu; ta razlika ne daje dozvolu za njihovo kopiranje u Audit skladiste ili tehnicke
logove. Akter i korelacija uzimaju se iz serverski potvrdjenog konteksta, a ne iz
proizvoljnih HTTP zaglavlja. Runtime nad Audit skladistem nema UPDATE, DELETE, TRUNCATE ili DDL
prava; migracije i administrativno odrzavanje su odvojeni od web zahtjeva.

## Dopuna: administratorsko otkljucavanje

Ovaj tok postoji u implementaciji, a nije bio prikazan u polaznoj PDF skici.
Prikazana operacija uklanja blokadu lozinke; ne predstavlja zavrsenu integraciju
otkljucavanja MFA blokade.

![DFD - administratorsko otkljucavanje i transakcioni Audit](diagrams/luka-dfd-unlock.png)

[Vektorska verzija za uvecavanje](diagrams/luka-dfd-unlock.svg).

<details>
<summary>Mermaid izvor za uredjivanje dijagrama</summary>

```mermaid
%%{init: {"theme": "base", "themeVariables": {"background": "#ffffff", "primaryTextColor": "#111827", "lineColor": "#334155", "edgeLabelBackground": "#ffffff", "clusterBkg": "#ffffff", "clusterBorder": "#cbd5e1"}}}%%
flowchart LR
  E3["Administrator"]
  subgraph SERVER["Serverska granica povjerenja"]
    P5(("Provjera admin prava<br/>i otkljucavanje"))
    D3[("Nalozi i blokade")]
    P6(("Transakcioni<br/>Audit upis"))
    D4[("Audit zapisi")]
    D3 -->|"Ciljni nalog i aktivna blokada"| P5
    P5 -->|"Uklanjanje blokade u transakciji"| D3
    P5 -->|"account.unlocked i ista transakcija"| P6
    P6 -->|"Validiran dogadjaj"| D4
    D4 -->|"Potvrda ili neuspjeh upisa"| P6
    P6 -->|"Recorded / Rejected / Unavailable"| P5
  end
  E3 -->|"Session cookie i ciljni nalog"| P5
  P5 -->|"Rezultat operacije"| E3

  classDef actor fill:#ffffff,stroke:#334155,color:#111827,stroke-width:2px;
  classDef process fill:#e0f2fe,stroke:#075985,color:#111827,stroke-width:2px;
  classDef store fill:#f1f5f9,stroke:#475569,color:#111827,stroke-width:2px;
  class E3 actor;
  class P5,P6 process;
  class D3,D4 store;
  linkStyle default stroke:black,stroke-width:3px;
  style SERVER fill:#ffffff,stroke:#cbd5e1,stroke-width:1.5px,stroke-dasharray:6 4
```

</details>

`account.unlock` je sistemska akcija. Servis dodatno provjerava administratora
i zabranjuje samootkljucavanje. Uspjesan `account.unlocked` ima potvrdenog aktera,
ciljni nalog i `lockoutKind=password`. Promjena stanja i Audit upis potvrde se
zajedno; neuspjeh pripreme dogadjaja ili upisa ne smije dovesti do commit-a.

## Granice prikaza i osjetljivi podaci

- Proces Audit je skracen prikaz pripreme, validacije i javnih ugovora
  `ITrustedAuditWriter` / `ITransactionalAuditWriter`, a ne novi servis u kodu.
- Pripremljen dogadjaj nije dokaz trajnog upisa. Poslovni tok provjerava rezultat
  upisa prije commit-a; kod 429 pokusaj upisa je ogranicen rokom i best effort.
- Lozinke, cookie-ji, tokeni, TOTP tajne i slobodni tekst zahtjeva ne prenose se
  u ove Audit detalje. Puna IP adresa se ne dodaje u dogadjaj za IP throttling;
  postojeci `auth.login` ima zaseban dozvoljeni detalj izvornog IP-a.
- Administriranje grantova, detalji MFA toka, UI i unutrasnjost limiter/lockout
  algoritma nisu razradjeni. Njihov izostanak ne znaci da pripadaju Lukinom dijelu.

## Veza sa implementacijom

| Odgovornost | Izvor |
| --- | --- |
| REV prava i odvajanje duznosti | [RevisionPermissions](../../../backend/Platform.Api/Security/RevisionAuthorization/RevisionPermissions.cs), [RevisionApprovalPolicy](../../../backend/Platform.Api/Security/RevisionAuthorization/RevisionApprovalPolicy.cs) |
| Poslovni tok i transakcija | [ReviewService](../../../backend/Platform.Api/Modules/RevisionReviews/ReviewService.cs) |
| REV Audit dogadjaji | [RevisionAuditEventFactory](../../../backend/Platform.Api/Security/RevisionAuthorization/RevisionAuditEventFactory.cs) |
| Centralni Audit odbijanja | [CentralAccessAuditWriter](../../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs) |
| Identity Audit i administratorsko otkljucavanje | [IdentityAuditProducer](../../../backend/Platform.Identity/Services/Audit/IdentityAuditProducer.cs), [UnlockAccount](../../../backend/Platform.Identity/Services/Accounts/UnlockAccount.cs) |

Za aktuelne zavisnosti i granice dokaza pogledati [KT2-STATUS](KT2-STATUS.md),
a za arhitekturne odluke i transakcione granice [ADR-001](ADR-001.md).


## Dodatne veze sa kodom i dokazima

- [Ulazni identitet i status naloga](../../../backend/Platform.Api/Security/RevisionAuthorization/RevisionRequestIdentity.cs)
  i [rute / entry provjera](../../../backend/Platform.Api/Modules/RevisionReviews/ReviewEndpoints.cs).
- [Registracija politika](../../../backend/Platform.Api/Security/RevisionAuthorization/RevisionAuthorizationRegistration.cs),
  [dozvole](../../../backend/Platform.Api/Security/RevisionAuthorization/RevisionPermissions.cs)
  i [serverski citac resursa](../../../backend/Platform.Api/Security/RevisionAuthorization/RevisionResourceReader.cs).
- [Odbijeni zahtjevi i tehnicki alarm](../../../backend/Platform.Api/Security/AccessAudit/CentralAccessAuditWriter.cs),
  [audit sadrzaj](../../../backend/Platform.Api/Security/RevisionAuthorization/RevisionAuditEventFactory.cs)
  i [transakcijski poslovni tok](../../../backend/Platform.Api/Modules/RevisionReviews/ReviewService.cs).
- [Postojeci HTTP/PostgreSQL testovi](../../../backend/Platform.Laboratories.IntegrationTests/RevisionHttpWorkflowTests.cs):
  `AuthorizedHttpFlow_CreatesReadsSubmitsReturnsAndPublishes_WithDurableAudit`,
  `DeniedRevisionEntry_PersistsAnonymousAuditWithServerCorrelation`,
  `RevokedCourseGrant_DeniesNextHttpRead_AndPersistsDenial`,
  `SelfApprovalHttp_FollowsPersistedCoursePolicy` i
  `FailedAudit_RollsBackHttpSubmitAndReceipt`.
- [Politike, ukljucujuci account.unlock](../../../backend/Platform.Tests/RevisionAuthorization/RevisionActionPolicyTests.cs),
  [odluke](ADR-001.md) i [postojeci dokazi testiranja](TEST-EVIDENCE.md).

Produkcioni Program ne registruje stari RevisionAuditForwarder uz centralni writer.
To bi moglo duplirati denial zapise. Poslovni audit i dalje koristi zaseban javni
transakcijski ugovor. Aktuelno izvrsavanje testova navodi [KT2-DEMO](KT2-DEMO.md).
