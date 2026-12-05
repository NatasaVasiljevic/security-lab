# DFD: Markov doprinos u REV-01 / REV-02 / REV-05

Autor: Marko Roksandić, tim 4. Vizuelna verzija: 4.12.2026.

Obim individualnog doprinosa: slučajevi upotrebe i HTTP API za revizije laboratorija
(`Platform.Api/Modules/RevisionReviews`). To obuhvata kreiranje nacrta, predaju,
odobravanje i vraćanje, ponovnu validaciju i dodelu broja pri objavi, idempotentnost
i prikaz istorije odluka. Provera prava (Luka), skladišta laboratorija i Audit modul
prikazani su kao povezane zavisnosti drugih članova tima. To što su na dijagramu ne
znači da su moj rad.

![DFD: kreiranje nacrta, pregled i odluka, validacija i objava](diagrams/marko-dfd-overview.png)

[Otvori SVG za uvećavanje i uređivanje](diagrams/marko-dfd-overview.svg).

## Kako čitati prikaz

- Pravougaonik izvan isprekidanog okvira je spoljni akter, krugovi su procesi, a
  cilindri logička skladišta. Strelice prikazuju podatke i smer prenosa.
- Isprekidani okvir je serverska granica poverenja. Sve što klijent pošalje proverava
  se unutar nje, a kurs, autor i prava čitaju se iz pouzdanih serverskih izvora.
- P1 i D4 su isti kao P1 i D1 na [Lukinom dijagramu](../REV-05-authorization/DATA-FLOW.md).
  Ponovljeni su da bi se videlo odakle dolazi odluka o pristupu, a ne označavaju
  dodatni servis.
- Skladišta su logička. D2 obuhvata revizije, politike kursa, definicije, potvrde
  operacija i snapshot-e objave, a sve to se upisuje u jednoj transakciji.

## Šta je moj deo

| Oblast | Doprinos i pravilo |
| --- | --- |
| Kreiranje nacrta (P2) | Laboratorija mora postojati i pripadati pozivaocu, kurs se čita sa servera, a ne iz zahteva, i politika kursa mora postojati. Vraćaju se ID, verzija i hash. Pri neuspehu ne nastaje ni revizija ni definicija. |
| Pregled i odluka (P3) | Predaja, odobrenje i vraćanje traže tačnu verziju (`rowVersion`) i hash sadržaja koji je pregledač video. Promenjen sadržaj daje `409` (TOCTOU). Red revizije se zaključava, pa dve odluke ne mogu da se prepletu. |
| Komentar | Vraćanje traži obrazloženje (najviše 1000 znakova), odobrenje ga prima opciono, a predaja nikad. |
| Validacija i broj (P4, P3) | Pri odobrenju se sačuvana definicija ponovo validira (REV-02). Neispravna daje `422` bez objave. Tek tada P3 dodeljuje sledeći broj za laboratoriju (REV-01), bez rupa i duplikata, i čuva tačne bajtove kao snapshot. |
| Idempotentnost | Ponovljen zahtev sa istim `Idempotency-Key` vraća isti ishod, bez druge odluke i bez druge objave. Isti ključ sa izmenjenim zahtevom daje `409`. |
| Audit (D3) | Odluka se potvrđuje (commit) tek kada je Audit zapis upisan u istoj transakciji. Bez potvrde Audita nema promene stanja. |
| Istorija (D5) | Autor i akteri odluka prikazuju se e-mailom naloga iz Identity modula. Ako nalog ne postoji ili čitanje ne uspe, prikazuje se ID. To samo čitanje ne utiče na prava. |

Odgovori na grešku ne otkrivaju unutrašnje detalje: korisnik dobija samo šifru
(`not_found`, `revision_changed`, `validation_failed`, `storage_failure`, ...), a
log sadrži `CorrelationId` bez detalja izuzetka.

## Granice ovog dijagrama

Ovo je sažet prikaz individualnog doprinosa, a ne detaljan prikaz celog timskog
sistema. Pravila politika pristupa i mapiranje Audit događaja opisuje Lukin deo.
Frontend stranice za pregled i istoriju (Daniel) nisu prikazane, jer koriste isti
HTTP ugovor kao akter na dijagramu. Detaljni ugovor, statusni kodovi i provere su u
[REV-05-use-cases-api.md](../REV-05-use-cases-api.md).
