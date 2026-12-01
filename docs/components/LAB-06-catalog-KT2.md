# LAB-06: katalog za studenta - KT2, Osoba 7

**Tim:** 20
**Zahtevi:** LAB-02 (metapodaci u katalogu), LAB-06 (zaključana laboratorija jasno prikazuje uslov otključavanja)

## Obim

Student u katalogu (`/catalog`) na kartici svake laboratorije vidi naziv, cilj, tip, težinu i oznake. Ako je laboratorija zaključana, kartica prikazuje šta prvo treba završiti.

- Lista laboratorija: `GET /api/catalog/` (Osoba 5).
- Stanje zaključavanja za svaku laboratoriju: `GET /api/laboratories/{id}/access` (Osoba 9).
- Nazivi nedostajućih preduslova uzimaju se iz istog odgovora kataloga. Laboratorija koju student ne sme da vidi prikazuje se kao "Laboratorija koja vam trenutno nije dostupna", bez otkrivanja ID-ja.

Kod: `frontend/src/components/catalog/` (`LabCatalog.tsx`, `LabCard.tsx`, `catalogApi.ts`).

## Pravilo

Ekran samo prikazuje odluku servera i nikad sam ne odlučuje da li je laboratorija otključana. Ako server ne vrati ispravnu odluku (greška, 401, 503 ili neispravan odgovor), kartica prikazuje "Stanje nepoznato", nikad "Otključano".

## Testovi

Frontend (`LabCatalog.test.tsx`, 23 testa), između ostalih:

- kartica prikazuje metapodatke;
- zaključana laboratorija prikazuje uslov otključavanja;
- otključana laboratorija ne prikazuje uslov;
- nepoznato stanje se ne prikazuje ni kao zaključano ni kao otključano;
- neprijavljen korisnik, greška servera i neispravan odgovor daju poruku, a ne otključano stanje.

Backend integracioni test (`backend/Laboratories.Tests/CatalogAccessIntegrationTests.cs`): kroz prave rute i pravu sesiju studenta proverava katalog i stanje pristupa (otključano, zaključano sa nedostajućim preduslovom, otključano zbog završenog preduslova, 401 bez prijave, skrivena laboratorija nije u katalogu i `/access` vraća 404).

Pokretanje:

    cd frontend
    npm test
    cd ..
    dotnet test backend/SecurityLab.slnx

## Spisak preostalih ograničenja za odbranu

1. **Podaci o završenim laboratorijama nisu povezani.** Server koristi `NoCompletedLaboratories`, pa se nijedna laboratorija ne računa kao završena. Laboratorija sa preduslovom je zato uvek zaključana. Ovo je namerno bezbedno (fail-closed) dok se ne poveže pravi izvor podataka o završenim pokušajima.
2. **Provera preduslova pri pokretanju pokušaja nije povezana.** Pokretanje pokušaja je ASN-04 (tim 15). LAB-06 nudi `IPrerequisiteAccessService`, ali pokretanje ga još ne poziva.
3. **Trajno čuvanje zavisi od baze.** Bez podešenih connection string-ova (npr. `ConnectionStrings:Authoring`) podaci su u memoriji i nestaju posle restarta. Za demonstraciju je potreban Docker sa PostgreSQL bazom prema README uputstvu.
4. **Jedan zahtev za stanje po laboratoriji.** Katalog za svaku laboratoriju posebno poziva `/access`. Za mali broj laboratorija je to u redu; za veliki bi trebalo zajedničko stanje u jednom odgovoru.
5. **Privremeni podaci samo u mock režimu.** `fakeCatalog.ts` se koristi samo uz `npm run dev:mock`. Obični `npm run dev` i produkcija uvek koriste pravi server.
6. **Nastavnički ekran za preduslove (Osoba 10)** traži ručni unos ID-ja laboratorije i prikazuje ID-jeve umesto naziva.

## Demonstracija (Osoba 7)

1. Pokrenuti backend i frontend prema README uputstvu (bez `mock` režima).
2. Prijaviti se kao student kursa i otvoriti `/catalog`.
3. Pokazati otključanu laboratoriju (bez uslova) i zaključanu laboratoriju sa spiskom šta prvo treba završiti.
4. Pokazati da posle dodavanja preduslova kroz nastavnički ekran (Osoba 10) zavisna laboratorija postaje zaključana.

## Otvoreno pitanje

Katalog ima i pretragu i filtere iz podele za KT1. KT2 uputstvo pretragu i filtere navodi kao zahtev drugog tima (LAB-05). Odluka da li ostaju čeka potvrdu tima ili asistenta.