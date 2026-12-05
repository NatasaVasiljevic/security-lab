# Dijagrami toka podataka (DFD) — ACC-02 i ACC-07

**Tim:** 10  
**Projektne celine:** ACC-02 (J), ACC-07 (P)  
**Namena:** Završna odbrana projekta (predrok)  
**Referentno stanje:** grana `main`, 04.12.2026, snimak `5daf6e3` nakon integracije ACC-07 (#441).

## 1. Opseg

- **ACC-02 — Dodela studenta kursu.** Ovlašćeni nastavnik kursa ili administrator upisuje studenta. Isti nalog može imati najviše jedno aktivno članstvo u istom kursu.
- **ACC-07 — Privremena delegirana dozvola.** Nastavnik kursa ili administrator privremeno daje aktivnom asistentu tog kursa pravo da čita audit događaje. Jedina radnja koju ova verzija prihvata za dodelu je **`audit.events.read`**.

Čvorovi predstavljaju logičke procese, module i izvore podataka u modularnom monolitu Security Lab, a ne zasebne mikroservise. Oznake E1–E5 važe u okviru odgovarajućeg dijagrama. D1 u oba dijagrama označava isto skladište članstava. Prikaz je usklađen sa kodom na `main`, a detalji drugih modula prikazani su samo na granicama relevantnim za ACC-02 i ACC-07.

## 2. ACC-02 — Upis studenta na kurs

**Osnova dijagrama:** grana `main`. Ulazna tačka je `POST /api/courses/{courseId}/members`, a radnja za autorizaciju je `course.member.enroll`.

```mermaid
flowchart LR
    E1["E1 Pozivalac"]

    subgraph SERVER["TB1 · Serverska obrada"]
        direction LR
        E2["E2 Identity, Course i Access - ugovori"]
        P1(("P1 Provera upisa"))
        P2(("P2 Čuvanje članstva"))
        E3["E3 Audit modul"]
    end

    subgraph DATA["TB2 · Skladište"]
        D1[("D1 Članstva u kursu")]
    end

    E1 -->|"F1 Kurs i student"| P1
    E2 -->|"F2 Identitet, pravo i stanje"| P1
    D1 -->|"F3 Aktivno članstvo i uloga"| P1
    P1 -->|"F4 Podaci za upis"| P2
    P1 -->|"F5 Ishod provere"| E1
    P2 -->|"F6 Novo aktivno članstvo"| D1
    D1 -->|"F7 Ishod upisa članstva"| P2
    P2 -->|"F8 Ishod čuvanja"| E1
    P2 -->|"F9 Audit upisa"| E3
    style SERVER fill:transparent,stroke:#64748b,stroke-width:1.4px,stroke-dasharray:6 4
    style DATA fill:transparent,stroke:#64748b,stroke-width:1.4px,stroke-dasharray:6 4
```

| Tok | Podaci i značenje |
|---|---|
| F1 | Zahtev za upis sadrži kurs iz putanje i nalog studenta iz tela zahteva. Server utvrđuje identitet pozivaoca iz aktivne sesije. |
| F2 | Access proverava da li je pozivalac aktivni nastavnik traženog kursa ili aktivni konfigurisani administrator. Podaci o kursu i nalogu studenta služe proveri da li kurs postoji i nije arhiviran i da li je nalog aktivan. |
| F3 | Politika proverava nastavničko članstvo pozivaoca kada pozivalac nije administrator. Servis proverava da li primalac već ima aktivno članstvo. |
| F4 | Posle uspešnih provera slede podaci o kursu, studentu, ulozi, vremenu i pozivaocu potrebni za upis i audit. |
| F5 | Ako neki uslov nije ispunjen ili potrebne podatke nije moguće proveriti, pozivalac dobija odgovarajući ishod. |
| F6 | P2 upisuje aktivno članstvo sa ulogom studenta u transakciji. |
| F7 | D1 daje rezultat pokušaja upisa reda članstva, uključujući konflikt jedinstvenog indeksa. Konačan ishod operacije sastavlja P2. |
| F8 | P2 objedinjuje ishod zaključavanja kursa, upisa i audita. Uspeh vraća tek posle potvrde transakcije. Ako zaključavanje pokaže da je kurs arhiviran ili ne postoji, vraća odgovarajući ishod i preskače upis. |
| F9 | Događaj `course.member.role.changed` beleži dobijanje uloge studenta. Audit koristi istu transakciju kao F6. Neuspešan audit sprečava potvrdu upisa. |

**Pravilo jedinstvenosti.** Provera u P1 otkriva postojeći upis. Jedinstveni PostgreSQL indeks nad parom `(CourseId, AccountId)` za aktivne redove štiti i od istovremenih upisa. P2 pri upisu koristi i zaključavanje kursa u transakciji kako arhiviranje kursa ne bi prošlo neprimećeno tokom upisa. Neaktivno članstvo samo po sebi dopušta novi upis ako su ostali uslovi ispunjeni.

**Kontrolisani ishodi.** Pri čitanju se razlikuju pronađen podatak (`Found`), odsutan podatak (`NotFound`), nedostupan izvor (`Unavailable`) i druga greška izvora (`Failed`). Servis vraća ishode kao što su `Enrolled`, `Forbidden`, `AlreadyEnrolled`, `CourseArchived`, `Unavailable` i `Failed`. Ako autorizaciona politika ne može da potvrdi potrebno članstvo, odbija zahtev.

## 3. ACC-07 — Privremena delegirana dozvola

**Osnova dijagrama:** grana `main` (ACC-07 PR #441). P3 obuhvata upravljanje delegacijama, P4 čitanje važećih prava pri zahtevu, a P5 naknadnu evidenciju isteka. Javni API podržava `POST /api/courses/{courseId}/delegations`, `POST /api/courses/{courseId}/delegations/{delegationId}/revoke` i `GET /api/courses/{courseId}/delegations`.

P3 koristi autorizacione akcije `course.member.delegation.grant`, `course.member.delegation.revoke` i `course.member.delegation.read`. Poslednja služi za pregled **liste delegacija**. Radnja `audit.events.read` služi za pregled **audit događaja kursa** preko `GET /api/courses/{courseId}/audit-events` (AUD-06) i jedina se trenutno može dodeliti asistentu. E4 objedinjuje zaštićeno čitanje i proveru pristupa. E5 predstavlja ugovor za audit promena delegacije.

```mermaid
flowchart LR
    E1["E1 Pozivalac koji upravlja"]
    E2["E2 Korisnik koji traži pristup"]

    subgraph SERVER["TB1 · Serverska obrada"]
        direction LR
        E3["E3 Serverski kontekst i ugovori"]
        P3(("P3 Upravljanje delegacijama"))
        P4(("P4 Provera važenja"))
        P5(("P5 Evidencija isteka"))
        E4["E4 AUD-06 i Access"]
        E5["E5 Audit promena"]
        T1["T1 Serversko UTC vreme"]
    end

    subgraph DATA["TB2 · Skladišta"]
        D1[("D1 Članstva")]
        D2[("D2 Delegacije")]
    end

    E1 -->|"F10 Zahtev za upravljanje"| P3
    E3 -->|"F11 Identitet i ovlašćenje"| P3
    P3 -->|"F12 Dodela ili opoziv"| D2
    P3 -->|"F13 Rezultat ili lista"| E1
    P3 -->|"F14 Audit promene"| E5
    E2 -->|"F15 Zahtev za resurs"| E4
    E3 -->|"F16 Identitet i kontekst"| E4
    E4 -->|"F17 Korisnik i kurs"| P4
    D1 -->|"F18 Članstvo i uloga"| P4
    D2 -->|"F19 Važeće radnje"| P4
    T1 -->|"F20 UTC pri zahtevu"| P4
    P4 -->|"F21 Članstvo i prava"| E4
    E4 -->|"F22 Strana ili greška"| E2
    D1 -->|"F23 Članstvo u kursu"| P3
    D2 -->|"F24 Delegacije kursa"| P3
    T1 -->|"F25 UTC pri upravljanju"| P3
    T1 -->|"F26 UTC pri obradi"| P5
    D2 -->|"F27 Isteci za evidenciju"| P5
    P5 -->|"F28 Oznaka evidencije"| D2
    P5 -->|"F29 Audit isteka"| E5
    style SERVER fill:transparent,stroke:#64748b,stroke-width:1.4px,stroke-dasharray:6 4
    style DATA fill:transparent,stroke:#64748b,stroke-width:1.4px,stroke-dasharray:6 4
```

| Tok | Podaci i značenje |
|---|---|
| F10 | Dodela: `courseId` iz putanje, `granteeId`, `action` i `expiresAt` iz tela. Opoziv: kurs i ID delegacije iz putanje. Pregled: kurs iz putanje. Identitet davaoca i `GrantedAt` ne preuzimaju se iz tela zahteva. |
| F11 | Server utvrđuje pozivaoca. Aktivni administrator ili aktivni nastavnik tog kursa sme da dodeljuje, opoziva i pregleda delegacije. Pri dodeli servis proverava i otvoren kurs i aktivan nalog primaoca. |
| F12 | Dodela čuva kurs, primaoca, radnju, davaoca, `GrantedAt` i `ExpiresAt`; za isti kurs, asistenta i radnju odbija drugu još aktivnu delegaciju. Opoziv postojeće aktivne delegacije postavlja `RevokedAt` i `RevokedBy`, bez brisanja istorije. |
| F13 | Pozivalac dobija kreiranu delegaciju, potvrdu opoziva, listu delegacija kursa sa trenutnim stanjem ili kontrolisan neuspeh. Ponovljena aktivna dodela iste radnje vraća konflikt (`delegation_already_active`, HTTP 409). |
| F14 | Dodela emituje `course.delegation.granted`, a opoziv `course.delegation.revoked`. Svaki događaj se čuva u istoj transakciji kao njegova promena iz F12. |
| F15 | Korisnik traži pregled audit događaja kursa. Serverska obrada zahteva pokreće Access proveru za `audit.events.read`. |
| F16 | Access politika dobija identitet i status pozivaoca iz serverskog konteksta i referencu na konkretan resurs kursa. |
| F17 | Access politika za čitanje audita traži aktuelno članstvo za `accountId` i `courseId`. Radnju koju proverava već ima u zahtevu F15. |
| F18 | Čitač traži aktivno članstvo u zadatom kursu. Delegirane radnje učitava samo za ulogu asistenta. |
| F19 | Čitaju se radnje delegacija vezanih baš za tog asistenta i kurs, uz `GrantedAt <= now < ExpiresAt`, `RevokedAt == null` i `ExpiryRecordedAt == null`. |
| F20 | Čitač koristi trenutno serversko UTC vreme pri svakoj relevantnoj proveri, bez keširanja prava. |
| F21 | P4 vraća članstvo, ulogu i skup važećih radnji. Ako članstvo ne postoji ili njegovo čitanje ne uspe, vraća `null`, pa Access odbija pristup po tom osnovu. Ako otkaže samo čitanje delegacija, vraća potvrđeno članstvo sa praznim skupom delegiranih radnji. |
| F22 | E4 obuhvata AUD-06 obradu i njenu Access proveru. Odbijanje na autorizaciji daje 401/403 bez događaja. Posle dozvole zaštićeni upit ponovo proverava pristup, čita jednu stranu i beleži `audit.events.viewed`. Tek tada API korisniku šalje stranu (200, `Cache-Control: no-store`). Neispravni filteri mogu dati 400, a neuspeh čitanja ili obaveznog zapisa čitanja 503 bez strane. |
| F23 | Članstvo potvrđuje nastavničku ulogu pri proveri prava nastavnika i ulogu aktivnog asistenta pri izboru primaoca. |
| F24 | Za pregled se čitaju zapisi izabranog kursa. Lista može da sadrži i opozvane i istekle delegacije. |
| F25 | Server određuje vreme dodele i opoziva. Pri dodeli rok mora biti u budućnosti i najviše 90 dana od dodele. Za listu se stanje računa u trenutku pregleda. |
| F26 | P5 koristi trenutno UTC vreme da pronađe delegacije kojima je rok već istekao. |
| F27 | P5 čita neopozvane delegacije za koje je `ExpiresAt <= now` i čiji istek još nije evidentiran. |
| F28 | Uslovno upisivanje `ExpiryRecordedAt` u istoj transakciji sa F29 sprečava dvostruko beleženje. |
| F29 | Servisni akter upisuje `course.delegation.expired`. Ako audit ne uspe, oznaka iz F28 se ne potvrđuje i zapis može ponovo da se obradi. |

**Pravilo važenja i pristupa.** Delegacija daje pravo samo za odgovarajućeg asistenta, kurs i radnju, u intervalu `[GrantedAt, ExpiresAt)`, dok nije opozvana niti je njen istek evidentiran. Već pri `now == ExpiresAt` delegacija ne daje pravo; opoziv se takođe uvažava na sledećem zahtevu. Access može da odobri zahtev po drugom važećem osnovu, npr. aktivnom nastavniku tog kursa. F21 prenosi podatke na osnovu kojih Access odlučuje o ovlašćenju. F22 prenosi konačan HTTP odgovor AUD-06 rute.

**Okruženje za ovaj tok.** P4 prikazuje `StoreMembershipReader`, koji Membership podrazumevano registruje izvan režima `Development`. Lokalni razvojni host može koristiti demonstracioni čitač. Integracioni HTTP test izričito registruje `StoreMembershipReader` nad PostgreSQL skladištima.

**Audit isteka.** P5 između krugova čeka pet minuta i u jednom krugu obrađuje do 100 zapisa. Istek i opoziv imaju međusobno isključive uslovne izmene, tako da isti zapis ne može biti uspešno evidentiran i kao opozvan i kao istekao. Ako čuvanje audit zapisa ne uspe, pripadajuća promena se ne potvrđuje i istek može biti pokušan u narednom krugu. Raspored P5 **ne produžava** važenje delegacije: pristup određuju aktuelni podaci i Access u trenutku zahteva.

## 4. Granice poverenja i oznake

- **TB1 — klijent / server.** Klijent šalje identifikatore i podatke zahteva. Server utvrđuje pozivaoca, proverava radnju nad konkretnim kursom i koristi svoje UTC vreme.
- **TB2 — serverska obrada / skladište.** Moduli pristupaju podacima preko serverskih ugovora i skladišta. D1 i D2 su logička skladišta u PostgreSQL-u. Ograničenja i transakcije štite jedinstvenost i doslednost promena.
- **Međumodulski ugovori.** Membership obezbeđuje podatke o članstvu i važećim radnjama, Access donosi odluku, a Audit učestvuje u transakcijama promena prava.

**Legenda.** E označava aktera ili povezani modul, P proces, D skladište, T izvor vremena, a F usmereni tok podataka. Isprekidan okvir označava granicu poverenja. Puna strelica označava tok na grani navedenoj iznad dijagrama.

## 5. Negativni scenariji

| Funkcionalnost | Scenario | Očekivani ishod |
|---|---|---|
| Obe | Pozivalac nije potpuno prijavljen ili nema potrebno pravo | Zahtev se odbija. Identitet naveden u telu zahteva ne može zameniti serverski identitet. |
| Obe | Nastavnik pokuša da upravlja drugim kursom samo na osnovu svoje nastavničke uloge | Provera članstva vezana je za konkretan kurs. Upis ili upravljanje delegacijom se odbija. |
| ACC-02 | Arhiviran ili nepostojeći kurs, nepostojeći ili neaktivan nalog studenta | Upis se odbija. |
| ACC-02 | Ponovljen ili istovremen pokušaj upisa istog naloga u isti kurs | Ostaje najviše jedno aktivno članstvo. Pokušaj duplog upisa završava se konfliktom (`already_enrolled`, HTTP 409). |
| ACC-02 | Greška pri čitanju članstva | U autorizaciji sledi odbijanje. Kod provere prethodnog upisa servis vraća tehnički neuspeh, pa greška čitanja ne otvara mogućnost za novi upis. |
| ACC-07 | Samodelegiranje, nepodržana radnja (`lab.read`, `attempt.read.course`, `attempt.review`, `course.read`), rok u prošlosti, rok jednak trenutku dodele ili duži od 90 dana | Zahtev za dodelu je neispravan (`invalid_input`, HTTP 400). Delegacija se ne čuva. |
| ACC-07 | Primalac je blokiran ili nema aktivno članstvo asistenta u tom kursu | Dodela se odbija. Blokiranom korisniku ni ranije dodeljena delegacija ne daje pristup. |
| ACC-07 | Asistent pokuša da koristi tuđu, opozvanu ili isteklu delegaciju, ili svoju delegaciju u drugom kursu | Provera ne vraća traženo pravo na osnovu te delegacije; pristup kursnom auditu se odbija ako nema drugog važećeg osnova. |
| ACC-07 | Ponovna ili istovremena dodela iste aktivne radnje istom asistentu u istom kursu | Postoji samo jedna aktivna delegacija te radnje; dodatni zahtev dobija konflikt (`delegation_already_active`, HTTP 409). |
| ACC-07 | Opoziv i pozadinsko evidentiranje isteka iste delegacije pokušaju da uspeju istovremeno | Uslovni upis dopušta samo odgovarajući konačni prelaz; ne nastaju oba audit događaja za istu promenu. |
| ACC-07 | Čitanje delegacija ne uspe pri zahtevu za audit događaje | Potvrđeno članstvo ostaje dostupno sa praznim skupom delegiranih radnji. Asistent po tom osnovu ne dobija pristup. |
| Obe | Audit ne može da sačuva događaj o upisu, dodeli ili opozivu | Odgovarajuća promena se ne potvrđuje. Kod neuspeha audita isteka P5 kasnije ponavlja evidenciju, dok delegacija ostaje istekla. |
| Obe | Baza ili drugi izvor podataka otkaže tokom provere prava ili posle nje | Autorizacija radi po principu *fail-closed* (odbijanje pristupa). Membership rute posle autorizacije tehničke ishode mapiraju na `unavailable`/503 ili `unexpected`/500. AUD-06 za neuspešno čitanje strane ili beleženje pregleda vraća 503 bez sadržaja strane. |

## 6. Stanje realizacije za završnu odbranu

| Funkcionalnost | Potvrđeno stanje na `main` (04.12.2026) |
|---|---|
| ACC-02 (J) | Implementirani su API upis studenta, politika nastavnika/administratora, provere kursa i naloga, kontrola jednog aktivnog članstva, zaštita konkurentnih upisa i transakcioni audit `course.member.role.changed`. |
| ACC-07 (P) | PR #441 je spojen u `main`. Implementirani su dodela, opoziv i pregled delegacija, pravila primaoca i trajanja, jedna aktivna delegacija po `(kurs, asistent, radnja)`, važeća prava pri svakom zahtevu, integrisana AUD-06 ruta za `audit.events.read`, audit promena i P5 za istek. |
| Bezbednosne provere | Očekivani neuspešni ishodi koriste Result Pattern; nedostupan izvor ne daje nova prava. U kodu postoje PostgreSQL i HTTP testovi za upis, dodelu, opoziv, istek i zaštićeno čitanje audita. |

**Osnova za proveru.** Projektni zahtevi: `docs/spec/PROJECT_SPECIFICATION_OIB.pdf`, odeljci 2.1, 3 i 4.2. ACC-02: `MembershipEndpoints`, `MembershipService`, `EfMembershipStore`, `CourseMemberConfiguration`. ACC-07: `DelegationActions`, `ManageCourseDelegationsPolicy`, `DelegationEndpoints`, `EfDelegationStore`, `StoreMembershipReader`, `CourseAuditReadPolicy`, `CourseAuditEventsEndpoint` i `DelegationExpiryRecorder`. Odgovarajući testovi uključuju `MembershipPostgresTests`, `DelegationPostgresTests`, `DelegationAcceptancePostgresTests` i `DelegatedAuditReadHttpTests`.
