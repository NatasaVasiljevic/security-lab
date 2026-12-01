
# ACC-01 — Frontend za upravljanje kursevima

## 1. Osnovni podaci

- Tim: Team 21
- Modul: ACC-01
- Komponenta: Frontend za upravljanje kursevima
- Autor: Aleksandar Skopljak
- GitHub: @aleksandarskopljak
- Grana: feature/acc01-frontend-final-alignment
- Ciljna grana: feature/acc-m2-final-fixes
- Tehnologije: React, TypeScript, Vite
- Testiranje: Vitest, React Testing Library
- Datum završne verifikacije: 01.12.2026.

## 2. Opis komponente

ACC-01 frontend omogućava prijavljenim i odgovarajuće
autorizovanim korisnicima kreiranje, pregled, pretragu,
filtriranje i arhiviranje kurseva.

Komponenta je usklađena sa zajedničkim mehanizmima
autentifikacije i komunikacije sa backendom.

Backend predstavlja autoritativni izvor podataka i
odgovoran je za donošenje odluka o autorizaciji.

Frontend je odgovoran za prikaz podataka, validaciju
korisničkog unosa, koordinaciju operacija i prikaz
odgovarajućih rezultata korisniku.

## 3. Implementirane funkcionalnosti

- Učitavanje kurseva dostupnih prijavljenom korisniku.
- Prikaz osnovnih informacija o kursevima.
- Prikaz detaljnih informacija o pojedinačnom kursu.
- Kreiranje novog kursa.
- Pretraga prema šifri, nazivu i opisu kursa.
- Filtriranje aktivnih i arhiviranih kurseva.
- Arhiviranje kursa uz prethodnu potvrdu korisnika.
- Prikaz datuma kreiranja i arhiviranja.
- Validacija i normalizacija korisničkog unosa.
- Prikaz uspješnih i neuspješnih operacija.
- Prikaz prazne liste i stanja učitavanja.
- Osvježavanje podataka nakon izvršenih operacija.
- Navigacija tastaturom i upravljanje fokusom.
- Responzivan korisnički interfejs.

Arhivirani kursevi ostaju dostupni za istorijski pregled
korisnicima koji imaju odgovarajuća prava pristupa.

Zabranu novih upisa na arhivirane kurseve sprovodi
backend.

## 4. Arhitektura komponenti

| Komponenta | Odgovornost |
| --- | --- |
| CoursesPage.tsx | Upravljanje stanjem stranice i koordinacija operacija |
| CourseForm.tsx | Unos podataka, validacija i prikaz grešaka |
| CourseList.tsx | Prikaz liste kurseva |
| CourseCard.tsx | Prikaz pojedinačnog kursa i dostupnih akcija |
| ArchiveCourseDialog.tsx | Potvrda arhiviranja i upravljanje fokusom |
| courseRules.ts | Validacija i normalizacija podataka |
| course.ts | Definicije TypeScript tipova |
| courses.ts | Komunikacija sa ACC-01 API endpointima |
| CoursesPage.css | Izolovani stilovi korisničkog interfejsa |

Komponenta koristi sljedeće zajedničke mehanizme
platforme:

- AuthContext
- team21Http
- apiFetch
- csrfFetch
- useTeam21Action

Frontend ne implementira zaseban sistem autentifikacije,
autorizacije ili HTTP komunikacije.

### 4.1. Integracija u glavnu aplikaciju

ACC-01 komponenta uključena je u App.tsx kroz
CoursesPage komponentu.

Prikazuje se na početnoj stranici aplikacije zajedno
sa ostalim komponentama platforme.

Tokom završnog usklađivanja nisu mijenjane zajedničke
rute niti komponente drugih članova tima.

## 5. Komunikacija sa backendom

| HTTP metoda | Endpoint | Namjena |
| --- | --- | --- |
| GET | /api/courses | Učitavanje dostupnih kurseva |
| GET | /api/courses/{id} | Pregled detalja kursa |
| POST | /api/courses | Kreiranje kursa |
| POST | /api/courses/{id}/archive | Arhiviranje kursa |

Sve operacije koriste zajednički mehanizam
autentifikovanih HTTP zahtjeva.

Frontend ne koristi hardkodovane identitete,
zaobilaženje autentifikacije niti X-Test-User
zaglavlje.

Zahtjevi se izvršavaju korišćenjem postojeće
Identity sesije i zajedničkog HTTP transporta.

### 5.1. Obrada HTTP odgovora

| HTTP status | Ponašanje frontenda |
| --- | --- |
| 200 | Prikaz uspješno učitanih podataka |
| 201 | Obrada uspješnog kreiranja kursa |
| 401 | Obrada gubitka autentifikacije i uklanjanje zaštićenog stanja |
| 403 | Prikaz poruke o nedostatku dozvole i odgovarajuće uklanjanje nedostupnih podataka |
| 404 | Obrada nedostupnog resursa i osvježavanje podataka kada je predviđeno |
| 409 | Obrada konflikta i osvježavanje zastarjelih podataka kada je predviđeno |
| Ostale greške | Prikaz kontrolisane poruke bez internih serverskih detalja |

Frontend ne donosi konačnu odluku o tome da li
korisnik ima dozvolu za izvršavanje operacije.

## 6. Validacija i normalizacija

Validacija korisničkog unosa vrši se prije slanja
zahtjeva za kreiranje kursa.

| Polje | Obavezno | Maksimalna dužina |
| --- | --- | --- |
| Šifra kursa | Da | 32 karaktera |
| Naziv kursa | Da | 200 karaktera |
| Opis kursa | Ne | 4000 karaktera |

Normalizacija podataka obuhvata:

- Uklanjanje vodećih i završnih razmaka.
- Pretvaranje šifre kursa u velika slova.
- Pretvaranje praznog opcionog opisa u null vrijednost.

U slučaju neispravnog unosa zahtjev se ne šalje
backendu, već se korisniku prikazuje odgovarajuća
poruka.

Neispravno polje dodatno se vizuelno označava i
automatski fokusira.

Validacija i normalizacija izdvojene su u
courseRules.ts.

Tokom završnog usklađivanja postojeća poslovna
pravila validacije nisu mijenjana.

Frontend validacija služi poboljšanju korisničkog
iskustva i ne zamjenjuje validaciju na backendu.

## 7. Bezbjednosni mehanizmi

### 7.1. Autentifikacija

Frontend koristi zajednički AuthContext za pristup
podacima o prijavljenom korisniku.

Neprijavljenom korisniku prikazuje se mogućnost
prijave, bez učitavanja podataka o kursevima.

Stanje komponente vezano je za identitet
prijavljenog korisnika.

Promjena identiteta ili završetak sesije uklanja
prethodno stanje komponente.

Frontend ne kreira sopstvene identitete,
sesije niti autentifikacione tokene.

### 7.2. Autorizacija

Backend odlučuje:

- Koje kurseve korisnik može pregledati.
- Da li korisnik može kreirati kurs.
- Da li korisnik može arhivirati kurs.

Prikazivanje, skrivanje ili onemogućavanje dugmadi
na frontendu ne predstavlja bezbjednosnu granicu.

Sve operacije moraju biti autorizovane na backendu.

Frontend ne pretpostavlja da uspješna autentifikacija
automatski znači posjedovanje odgovarajućih dozvola.

### 7.3. CSRF zaštita

Zahtjevi koji mijenjaju stanje sistema koriste
zajednički HTTP mehanizam sa CSRF zaštitom.

Frontend koristi postojeći csrfFetch i ne
implementira sopstveni mehanizam CSRF zaštite.

Zajednički transport odgovoran je za pravilno
prosljeđivanje CSRF zaglavlja.

### 7.4. Obrada gubitka pristupa

U slučaju isteka sesije ili gubitka prava pristupa,
zaštićeni podaci uklanjaju se sa korisničkog
interfejsa.

Nakon odbijene operacije ili zastarjelog stanja
kursa, kada je predviđeno, ponovo se učitava lista
kurseva koje backend dozvoljava korisniku da vidi.

Ako ponovno učitavanje ne uspije, zastarjeli podaci
uklanjaju se sa ekrana kada postoji rizik da više
nisu dostupni korisniku.

Prethodno učitani podaci ne smiju biti dostupni
drugom korisniku nakon promjene identiteta.

### 7.5. Obrada grešaka

Za očekivane neuspješne operacije koristi se
zajednička Team21Result apstrakcija, odnosno
Result Pattern.

Korisniku se prikazuju kontrolisane poruke
o greškama.

Ne prikazuju se:

- Stack trace informacije.
- Sirove serverske greške.
- Podaci o konekciji sa bazom.
- Osjetljivi tehnički detalji.

Razlikuju se neuspješna operacija i uspješno
izvršena operacija nakon koje osvježavanje
podataka nije uspjelo.

Uspješno izvršena operacija ne ponavlja se
automatski samo zbog neuspješnog osvježavanja
liste.

U provjerenim ACC-01 frontend programskim fajlovima
nije pronađeno eksplicitno bacanje exceptiona.

### 7.6. Konkurentne operacije

Zajednički useTeam21Action hook koristi se za
koordinaciju asinhronih operacija.

Tokom izvršavanja operacije odgovarajuće kontrole
su onemogućene.

Time se sprečava višestruko slanje istog zahtjeva
iz korisničkog interfejsa.

Zastarjeli odgovori obrađuju se u skladu sa
zajedničkim mehanizmom životnog ciklusa zahtjeva.

Promjena identiteta i uklanjanje komponente ne
smiju omogućiti zakasnjelim odgovorima da
ponovo prikažu prethodno zaštićeno stanje.

## 8. Pristupačnost korisničkog interfejsa

Prilikom završnog usklađivanja implementirana su
sljedeća unapređenja pristupačnosti:

- Eksplicitno povezivanje oznaka sa poljima forme.
- Označavanje obaveznih polja.
- Označavanje neispravnih polja pomoću aria-invalid.
- Povezivanje polja sa porukama i pomoćnim tekstovima
  pomoću aria-describedby.
- Automatsko fokusiranje neispravnog polja.
- Brojači unijetih karaktera.
- Vidljivi indikatori fokusa.
- Semantički prikaz datuma pomoću time elementa.
- Responzivan raspored komponenti.
- Podrška za prefers-reduced-motion.

### 8.1. Dijalog za arhiviranje

Arhiviranje kursa zahtijeva prethodnu potvrdu
korisnika kroz ArchiveCourseDialog komponentu.

Dijalog omogućava:

- Automatsko fokusiranje dugmeta za otkazivanje.
- Navigaciju pomoću Tab i Shift+Tab.
- Zadržavanje fokusa unutar dijaloga pri Tab navigaciji.
- Zatvaranje pomoću Escape tastera kada operacija
  nije u toku.
- Onemogućavanje akcija tokom arhiviranja.
- Vraćanje fokusa na dugme koje je otvorilo dijalog.
- Prebacivanje fokusa na naslov sekcije kada
  originalno dugme više nije dostupno.

Otkazivanje arhiviranja ne šalje zahtjev za
promjenu stanja kursa.

Navedeno ponašanje pokriveno je automatskim
testovima.

Potpuna ručna provjera dijaloga u stvarnom
browseru nije završena zbog ograničenja
pozitivnog end-to-end testiranja.

Automatski testovi ne predstavljaju potvrdu
potpune usklađenosti sa WCAG standardom.

### 8.2. Vizuelna unapređenja

Implementirani su:

- Jasnije razlikovanje aktivnih i arhiviranih kurseva.
- Unaprijeđen prikaz kartica.
- Grupisanje dostupnih akcija.
- Jasne poruke o greškama.
- Pomoćni tekstovi i brojači karaktera.
- Responzivan raspored forme i dijaloga.
- Vidljiva stanja fokusa i onemogućenih kontrola.

CSS stilovi ograničeni su na courses-page
komponentu kako ne bi uticali na ostale
module sistema.

## 9. Primijenjeni principi dizajna

### 9.1. Single Responsibility Principle

Svaka komponenta ima jasno definisanu
odgovornost.

CoursesPage koordinira operacije,
CourseForm upravlja unosom,
CourseList prikazuje listu,
CourseCard prikazuje pojedinačni kurs,
a ArchiveCourseDialog upravlja potvrdom
arhiviranja.

Validacija i komunikacija sa backendom
izdvojene su iz prezentacionih komponenti.

### 9.2. Dependency Inversion Principle

API operacije koriste zajedničku apstrakciju
za slanje HTTP zahtjeva.

Komponente ne implementiraju direktno
autentifikaciju, CSRF zaštitu i HTTP transport.

### 9.3. Separation of Concerns

Odvojene su odgovornosti vezane za:

- Korisnički interfejs.
- Upravljanje stanjem.
- Validaciju podataka.
- Komunikaciju sa backendom.
- Autentifikaciju.
- Prikaz i obradu grešaka.

### 9.4. Ponovna upotreba postojećih komponenti

Završno usklađivanje zasniva se na postojećim
zajedničkim mehanizmima KT2 implementacije.

Nisu uvedeni duplirani mehanizmi autentifikacije,
HTTP komunikacije, CSRF zaštite ili koordinacije
asinhronih operacija.

Postojeća poslovna pravila validacije zadržana
su u courseRules.ts.

## 10. Automatsko testiranje

Za testiranje su korišćeni Vitest i React
Testing Library.

| Testni fajl | Uspješni testovi | Novi testovi |
| --- | ---: | ---: |
| CoursesPage.test.tsx | 27 | 8 |
| courseRules.test.ts | 22 | 22 |
| ArchiveCourseDialog.test.tsx | 11 | 11 |
| CourseForm.test.tsx | 11 | 11 |
| CourseCard.test.tsx | 12 | 12 |
| Ukupno | 83 | 64 |

Sve navedene testne grupe uspješno su izvršene
u lokalnom razvojnom okruženju.

Ukupan broj testova kompletnog frontenda povećan
je sa 359 na 423.

### 10.1. Funkcionalni testovi

Testirane funkcionalnosti obuhvataju:

- Ponašanje prijavljenih i neprijavljenih korisnika.
- Učitavanje liste kurseva.
- Kreiranje kursa.
- Arhiviranje kursa.
- Pregled detalja kursa.
- Pretragu i filtriranje.
- Prikaz prazne liste.
- Otkazivanje arhiviranja.
- Osvježavanje podataka nakon operacija.

### 10.2. Bezbjednosni testovi

Testirani scenariji obuhvataju:

- Prisustvo CSRF zaglavlja.
- Odsustvo X-Test-User zaglavlja.
- Obradu odgovora 401, 403, 404 i 409.
- Uklanjanje podataka nakon gubitka pristupa.
- Uklanjanje podataka nakon odjave.
- Odbacivanje zakasnjelih odgovora.
- Sprečavanje višestrukog slanja zahtjeva.
- Sprečavanje prikaza sirovih serverskih grešaka.

Ovi testovi provjeravaju ponašanje frontenda
sa kontrolisanim serverskim odgovorima.

Ne predstavljaju zamjenu za backend
bezbjednosne i integracione testove.

### 10.3. Testovi validacije

Testirani su:

- Obaveznost šifre i naziva kursa.
- Maksimalne dužine svih polja.
- Granične vrijednosti.
- Uklanjanje nepotrebnih razmaka.
- Pretvaranje šifre u velika slova.
- Normalizacija opcionog opisa.
- Odbijanje neispravnog unosa.
- Prosljeđivanje normalizovanih podataka.

### 10.4. Testovi pristupačnosti

Testirani su:

- Povezivanje polja sa porukama grešaka.
- Označavanje neispravnih polja.
- Automatsko fokusiranje.
- Navigacija pomoću Tab i Shift+Tab.
- Zatvaranje dijaloga pomoću Escape.
- Onemogućavanje akcija tokom izvršavanja.
- Vraćanje fokusa nakon zatvaranja dijaloga.
- Fokusiranje naslova sekcije kada prethodno
  dugme više nije dostupno.

### 10.5. Testovi prikaza kartica

Testirani su:

- Prikaz aktivnih i arhiviranih kurseva.
- Prikaz osnovnih informacija.
- Prikaz datuma kreiranja i arhiviranja.
- Ponašanje kada opis ili datum arhiviranja
  nedostaje.
- Dostupnost odgovarajućih akcija.
- Prosljeđivanje ispravnog identifikatora kursa.
- Onemogućavanje akcija tokom izvršavanja
  operacije.

## 11. Arhitekturni dijagrami

Dokumentacija komponente obuhvata dva
ažurirana Mermaid dijagrama:

- [Dijagram arhitekture komponenti](ACC01_Component_Architecture.md)
- [Dijagram toka podataka](ACC01_Data_Flow.md)

Dijagram arhitekture prikazuje odgovornosti
komponenti i njihove zavisnosti.

Dijagram toka podataka prikazuje komunikaciju
korisnika, frontenda, zajedničkih bezbjednosnih
mehanizama i backend API-ja.

Prikaz oba Mermaid dijagrama provjeren je
nakon završnih izmjena.

## 12. Istorija razvoja

Prvobitna implementacija ACC-01 frontenda
uvedena je kroz PR #86.

Početna dokumentacija i arhitekturni dijagrami
uvedeni su kroz PR #158.

Završno usklađivanje izvršeno je na osnovu
zajedničke KT2 implementacije tima 21.

Polazna grana za završno usklađivanje:

    feature/acc-m2-final-fixes

Polazni commit:

    19a80f437fdda643fe41cf9e20d9b33a5b1b58ba

Grana završnog frontend doprinosa:

    feature/acc01-frontend-final-alignment

Završni doprinos obuhvata:

- Dodatne funkcionalne regresione testove.
- Jedinične testove validacije i normalizacije.
- Pristupačan dijalog za arhiviranje.
- Unaprijeđenu formu za kreiranje kursa.
- Unaprijeđen prikaz kartica kurseva.
- Izolovane i responzivne CSS stilove.
- Ažuriranje dokumentacije i dijagrama.

Ukupno su dodata 64 nova automatska testa.

## 13. Status verifikacije

Završna verifikacija izvršena je 01.12.2026.
godine na grani:

    feature/acc01-frontend-final-alignment

### 13.1. Automatska verifikacija

| Provjera | Rezultat |
| --- | --- |
| Ciljani ACC-01 frontend testovi | 83/83 PASS |
| Novi automatski testovi | 64 |
| Ukupan broj frontend testova prije izmjena | 359 |
| Ukupan broj frontend testova nakon izmjena | 423 |
| Uspješni frontend testovi | 423/423 |
| Neuspješni frontend testovi | 0 |
| Uspješni testni fajlovi | 36/36 |
| TypeScript provjera | PASS |
| Produkcioni build | PASS |

Komande korišćene za završnu verifikaciju:

    cd frontend
    npm ci
    npm test
    npm run build

Svi automatski frontend testovi uspješno su
izvršeni.

Produkcioni build uspješno je generisan nakon
završnih programskih izmjena.

Prilikom instalacije zavisnosti prijavljeno
je EBADENGINE upozorenje zbog lokalne Node.js
verzije.

Upozorenje nije spriječilo instalaciju,
izvršavanje testova niti produkcioni build.

Zavisnosti i package-lock.json nisu mijenjani
radi uklanjanja ovog upozorenja.

### 13.2. Ručna verifikacija

Ručna verifikacija izvršena je u lokalnom
Development okruženju sa pokrenutim frontend
i backend servisima i PostgreSQL bazom.

| Provjera | Rezultat |
| --- | --- |
| Pokretanje React aplikacije | PASS |
| Pokretanje ASP.NET Core API-ja | PASS |
| PostgreSQL konekcija za Identity | PASS |
| Identity migracije | PASS |
| Audit migracije | PASS |
| Konfiguracija Audit runtime uloge | PASS |
| Kreiranje razvojnih korisničkih naloga | PASS |
| Prijava kroz postojeći Identity sistem | PASS |
| Prikaz ACC-01 komponente | PASS |
| Komunikacija sa ACC-01 endpointom | PASS |
| Obrada HTTP 403 odgovora | PASS |
| Onemogućavanje kreiranja nakon odbijenog pristupa | PASS |
| Prikaz kontrolisane poruke o grešci | PASS |
| Uspješno učitavanje kurseva | Blokirano autorizacijom |
| Kreiranje kursa preko stvarnog API-ja | Nije potvrđeno |
| Arhiviranje kursa preko stvarnog API-ja | Nije potvrđeno |
| Trajno čuvanje podataka o kursevima | Nije potvrđeno |
| Ručna provjera pristupačnosti dijaloga | Nije završena |

Lokalno okruženje pripremljeno je prema
postojećoj dokumentaciji platforme.

Nisu mijenjani backend programski fajlovi
radi omogućavanja lokalne demonstracije.

### 13.3. Integraciona ograničenja

Prilikom pristupa ACC-01 komponenti nakon
uspješne autentifikacije backend je vratio:

    HTTP 403 Forbidden

Frontend je pravilno obradio odgovor,
prikazao kontrolisanu poruku o nedostatku
dozvole i onemogućio kreiranje kursa.

Isto odbijanje pristupa uočeno je i kod
ACC-06 komponente.

Pregledom trenutne backend implementacije
utvrđeno je da se za provjeru statusa
korisničkih naloga koriste:

- FakeAccountStatusReader u Development okruženju.
- DenyAllAccountStatusReader izvan Development
  okruženja.

Team21AccessSubjectProvider koristi rezultat
čitača statusa korisničkog naloga prilikom
formiranja autorizacionog subjekta.

ActiveAccountPolicy zahtijeva aktivan
korisnički nalog i odgovarajući oblik
autorizacionog zahtjeva.

Prema dokumentaciji tima, demo identiteti
nisu povezani sa stvarnim IDN korisničkim
nalozima.

Navedeno predstavlja vjerovatan uzrok
odbijenog pristupa.

Tačan status konkretnog prijavljenog naloga
u čitaču nije nezavisno potvrđen.

Konfiguracija Team21 baze i primjena migracija
za CoursesDbContext i GroupsDbContext nisu
završene u okviru ove frontend verifikacije.

Samo uključivanje demo podataka ne garantuje
autorizaciju stvarnog IDN korisnika.

Potpuno pozitivno end-to-end testiranje zavisi
od završetka odgovarajućih backend integracija,
konfiguracije Team21 baze i dostupnosti
autorizovanih korisničkih naloga.

Relevantna dokumentacija:

- [Development uputstvo platforme](../../DEVELOPMENT.md)
- [Team 21 README](../README.md)
- [KT2 Runbook](../kt2-member2/RUNBOOK.md)

### 13.4. Očuvanje bezbjednosnih kontrola

Tokom završnog usklađivanja nisu uvedeni:

- Zaobilaženje autentifikacije.
- Zaobilaženje autorizacije.
- Hardkodovani identiteti korisnika.
- X-Test-User zaglavlja.
- Lažne korisničke dozvole.
- Zasebni mehanizmi HTTP komunikacije.
- Izmjene backend autorizacionih politika.

Backend ostaje autoritativni izvor odluka
o pristupu.

Lokalna konfiguracija i lozinke nalaze se
u Git-ignorisanom .env fajlu i nisu dio
programskih izmjena.

Postojeće baze i Docker volumeni nisu
brisani radi lokalnog testiranja.

### 13.5. Granice verifikacije

Automatski frontend testovi koriste
kontrolisane serverske odgovore i ne
predstavljaju dokaz izvršavanja bezbjednosnih
kontrola na stvarnom backendu.

Sljedeće odgovornosti pripadaju backend
komponentama i zajedničkoj platformi:

- Autentifikacija i validacija sesija.
- Autoritativna provjera statusa naloga.
- Autorizacija korisničkih operacija.
- Trajno čuvanje podataka.
- Zabrana novih upisa na arhivirane kurseve.
- Centralizovano audit evidentiranje.

Uspješna primjena Audit migracija i
konfiguracija Audit runtime uloge ne
predstavljaju samostalnu potvrdu da se
sve ACC-01 operacije evidentiraju kroz
centralizovani Audit sistem.

Potrebna je posebna integraciona provjera
nakon završetka backend zavisnosti.

Automatski testovi pristupačnosti ne
predstavljaju potpunu potvrdu usklađenosti
sa WCAG standardom.

Završni frontend rezultati ne predstavljaju
potvrdu prolaska kompletnog CI sistema
nakon budućeg spajanja grana.

### 13.6. Provjera eliminacionih kriterijuma

Izvršena je završna statička provjera
ACC-01 frontend programskih fajlova.

Provjera je obuhvatila:

- frontend/src/pages/CoursesPage.tsx
- frontend/src/components/courses/CourseForm.tsx
- frontend/src/components/courses/CourseList.tsx
- frontend/src/components/courses/CourseCard.tsx
- frontend/src/components/courses/ArchiveCourseDialog.tsx
- frontend/src/lib/courseRules.ts
- frontend/src/api/courses.ts
- frontend/src/types/course.ts

Pretraženi su postojeći Git-praćeni
programski fajlovi i novi programski
fajlovi unutar courses direktorijuma.

Korišćene komande:

    git --no-pager grep -n -i -E "throw|exception|Promise\.reject|catch" -- frontend/src/pages/CoursesPage.tsx frontend/src/components/courses frontend/src/lib/courseRules.ts frontend/src/api/courses.ts frontend/src/types/course.ts

    Get-ChildItem frontend/src/components/courses -Recurse -File |
    Where-Object { $_.Name -notmatch '\.test\.' } |
    Select-String -Pattern '\bthrow\b|exception|Promise\.reject|\bcatch\b'

Obje komande izvršene su bez pronađenih
rezultata.

| Obrazac | Rezultat |
| --- | --- |
| throw | Nije pronađen |
| exception | Nije pronađen |
| Promise.reject | Nije pronađen |
| catch | Nije pronađen |

Za očekivane neuspješne operacije koristi
se zajednička Team21Result apstrakcija,
odnosno Result Pattern.

U provjerenim ACC-01 frontend programskim
fajlovima nije pronađeno eksplicitno
bacanje exceptiona.

Očekivane greške obrađuju se kontrolisanim
rezultatima operacija i odgovarajućim
korisničkim porukama.

Svih 423 frontend testa i produkcioni build
uspješno su izvršeni.

Ova provjera odnosi se na navedene ACC-01
frontend fajlove.

Ne predstavlja garanciju odsustva svih
mogućih runtime grešaka niti obuhvata
interne implementacije zajedničkih
biblioteka, backend komponenti i
programskih dijelova drugih članova tima.

## 14. Fajlovi završnog doprinosa

### 14.1. Programski fajlovi

| Fajl | Vrsta izmjene |
| --- | --- |
| frontend/src/pages/CoursesPage.tsx | Izmijenjen |
| frontend/src/pages/CoursesPage.css | Izmijenjen |
| frontend/src/components/courses/CourseForm.tsx | Izmijenjen |
| frontend/src/components/courses/CourseCard.tsx | Izmijenjen |
| frontend/src/components/courses/ArchiveCourseDialog.tsx | Novi |

### 14.2. Testni fajlovi

| Fajl | Vrsta izmjene |
| --- | --- |
| frontend/src/pages/CoursesPage.test.tsx | Izmijenjen |
| frontend/src/lib/courseRules.test.ts | Novi |
| frontend/src/components/courses/ArchiveCourseDialog.test.tsx | Novi |
| frontend/src/components/courses/CourseForm.test.tsx | Novi |
| frontend/src/components/courses/CourseCard.test.tsx | Novi |

### 14.3. Dokumentacija

| Fajl | Vrsta izmjene |
| --- | --- |
| docs/team-21/acc01-frontend/PROJECT_COMPONENT.md | Novi |
| docs/team-21/acc01-frontend/ACC01_Component_Architecture.md | Izmijenjen |
| docs/team-21/acc01-frontend/ACC01_Data_Flow.md | Izmijenjen |

Planirani obim završnog doprinosa:

- 5 frontend programskih fajlova.
- 5 frontend testnih fajlova.
- 3 dokumentaciona fajla.
- Ukupno 13 fajlova.

Od toga:

- 7 izmijenjenih fajlova.
- 6 novih fajlova.

Konačan spisak potvrđuje se pregledom Git
izmjena prije commita.

Nisu planirane izmjene backend programskih
fajlova niti zajedničkih infrastrukturnih
komponenti.

## 15. Uputstvo za završnu integraciju

### 15.1. Grane

Izvorna grana:

    feature/acc01-frontend-final-alignment

Predviđena ciljna grana:

    feature/acc-m2-final-fixes

Završni doprinos treba integrisati kroz
Pull Request i pregled koda.

Ne preporučuje se direktno spajanje u main
bez koordinacije sa odgovornim članom tima.

### 15.2. Provjera nakon spajanja

Nakon integracije potrebno je ponovo
izvršiti:

    cd frontend
    npm ci
    npm test
    npm run build

Na trenutnoj verziji grane očekivani
rezultat je:

- 36 uspješnih testnih fajlova.
- 423 uspješna frontend testa.
- 0 neuspješnih testova.
- Uspješan TypeScript pregled.
- Uspješan produkcioni build.

Broj testova nakon integracije može biti
veći ukoliko drugi članovi tima dodaju
nove testove.

Potrebno je potvrditi da postojeći ACC-01
testovi i bezbjednosne kontrole ostaju
funkcionalni.

### 15.3. Zajedničke zavisnosti

Prilikom spajanja potrebno je očuvati
postojeće ugovore zajedničkih komponenti:

- AuthContext
- team21Http
- apiFetch
- csrfFetch
- useTeam21Action
- Team21Result
- ACC-01 API endpointi

ACC-01 frontend ne zahtijeva uvođenje
dodatnog autentifikacionog sistema,
HTTP transporta ili novih poslovnih
pravila na backendu.

Eventualne promjene ugovora zajedničkih
komponenti potrebno je koordinisati
sa njihovim vlasnicima.

### 15.4. Preostala integraciona verifikacija

Nakon završetka backend integracije
potrebno je izvršiti pozitivnu ručnu
provjeru sljedećih scenarija:

1. Prijava odgovarajućeg aktivnog korisnika.
2. Uspješno učitavanje dostupnih kurseva.
3. Kreiranje novog kursa.
4. Odbijanje neispravnog korisničkog unosa.
5. Pregled detalja kursa.
6. Pretraga i filtriranje kurseva.
7. Otkazivanje arhiviranja.
8. Navigacija tastaturom kroz dijalog.
9. Uspješno arhiviranje kursa.
10. Prikaz datuma arhiviranja.
11. Očuvanje istorijskih podataka.
12. Provjera trajnog čuvanja podataka.
13. Provjera zabrane novih upisa na
    arhivirane kurseve na backendu.
14. Provjera odgovarajućih audit događaja.
15. Odjava i uklanjanje zaštićenog stanja.

Navedeni scenariji ne smiju se označiti
kao uspješno izvršeni dok stvarna
integraciona provjera nije završena.

## 16. Zaključak

Završno usklađivanje ACC-01 frontend
komponente obuhvata planirane funkcionalne,
bezbjednosne, vizuelne i dokumentacione
izmjene.

Implementacija zadržava zajedničke
mehanizme autentifikacije, autorizacije,
CSRF zaštite i HTTP komunikacije.

Dodavanjem 64 nova automatska testa
unaprijeđena je regresiona pokrivenost
komponente.

Rezultati završne verifikacije:

- 83/83 ciljana ACC-01 testa.
- 423/423 ukupna frontend testa.
- 36/36 uspješnih testnih fajlova.
- 0 neuspješnih testova.
- Uspješan produkcioni build.
- Uspješna statička provjera eksplicitnog
  bacanja exceptiona u navedenim fajlovima.
- Dva ažurirana arhitekturna dijagrama.
- Uspješna ručna provjera prikaza komponente
  i obrade odbijenog pristupa.

Pozitivna end-to-end verifikacija ostaje
otvorena do završetka potrebnih backend
integracija i konfiguracije odgovarajućih
korisničkih dozvola.

Frontend komponenta pripremljena je za
završni pregled koda i integraciju kroz
Pull Request.

Nisu uvedeni mehanizmi za zaobilaženje
postojećih bezbjednosnih kontrola.

## 17. Dopuna pri integraciji (Član 2, 2026-12-01)

Ovaj odeljak je dodao Team 21 Član 2 pri konsolidaciji M2 isporuke. Tekst odeljaka 1–16 je autorov i nije menjan. Ovde su samo podaci koji u njima nedostaju.

### 17.1. Naknadne izmene između PR #158 i PR #367

Na osnovu PR #86 i #158, Član 2 je u KT2 izmenio ACC-01 frontend:

| Commit | Izmena |
| --- | --- |
| `c25a5959` (M2-07) | `services/courseService.ts` zamenjen sa `api/courses.ts` preko zajedničkog `api/team21Http.ts` i `AuthContext.request` (sesija, CSRF, bez `X-Test-User`); detalji kursa; ponovno čitanje liste posle izmene |
| `649d7671` (T1) | `applyCourses`, `dropProtected`, `isAccessLoss`: detalji i dijalog prate listu sa servera; 401/403 brišu zaštićene podatke |
| `51996c97` (RP-03) | `Team21Result<T>`, `useTeam21Action`, statička provera bez `throw` |

PR #367 (`925c2261`) nadograđuje to stanje: odeljci 3–16 opisuju autorov završni doprinos.

### 17.2. Playwright testovi i PR #267

- 18 Playwright testova (T01–T18) prijavljeno je u PR #267 (2026-11-27). Ti testovi nisu u repozitorijumu, a Playwright nije zavisnost projekta. Automatski dokaz za ACC-01 su Vitest testovi iz odeljka 10.
- PR #267 je i dalje otvoren, a njegov sadržaj je zamenjen ovim PR-om (#367). Zatvaranje je odluka autora.

### 17.3. Napomena uz odeljak 13.6

Pretraga ključnih reči (`throw`, `catch`, `exception`, `Promise.reject`) pokazuje samo da ih u navedenim fajlovima nema. To **nije** provera kriterijuma eliminacije: zvanična pravila ispita nisu u repozitorijumu, pa je ta provera i dalje na čekanju (`docs/team-21/TEAM21-INTEGRATION-HANDOFF.md`, §12). Result Pattern dokazuju testovi ugovora u `frontend/src/api/team21Http.test.ts`.
