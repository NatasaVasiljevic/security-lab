# ADR-001: Evaluator ključ je poseban tip i posebna tabela

Datum: 2026-11-03, dopunjeno 2026-12-01. Status: prihvaćeno, na `main` (#44, #60, #75, persistence, #235).

## Kontekst

AUT-04 traži da klijent nikada unapred ne dobije tačne odgovore. Najčešći način da se to prekrši nije namerni endpoint, nego slučajno curenje: polje koje se doda u model laboratorije, `JOIN` u upitu za javni sadržaj, `ToString` u logu ili poruka greške koja ponovi unos. Pravilo „ne serijalizuj polje X“ se lako prekrši pri sledećoj izmeni.

## Odluka

1. Javni sadržaj (`LabPublicContent`) i ključ (`EvaluatorKey`) su dva odvojena tipa. Javni tip po konstrukciji nema polje za odgovor, pa ga ni jedan projektor ni serijalizator ne može izneti.
2. Čuvaju se u odvojenim tabelama (`lab_public_content`/`lab_public_task` i `lab_evaluator_key`), bez navigacije ili stranog ključa iz javnih redova ka ključu.
3. Jedini put do ključa za čitanje je `EvaluatorKeyReader`, u procesu, posle odluke o pristupu za `lab.key.read`. Ne postoji HTTP endpoint za čitanje ključa. Upis ide samo kroz `SaveEvaluatorKey` (`lab.key.write`), a HTTP odgovor je `204` bez tela.
4. Studentski prikaz i pregled pravi isti `StudentViewProjector`, koji ključ nikad ne dobija (AUT-07).
5. Tipovi koji nose odgovor (`EvaluatorKey`, `SaveEvaluatorKeyCommand`, `EvaluatorKeyAnswerInput`) imaju `ToString` bez odgovora; greške nose samo kod.

## Razmotrene alternative

- **Jedan model sa `[JsonIgnore]` na odgovoru:** odbačeno, jer zaštita zavisi od atributa koji se lako izostavi u novom DTO-u ili logu.
- **Ista tabela sa kolonom odgovora:** odbačeno, jer bi svaki upit za javni sadržaj morao da pazi na kolonu, a `SELECT *` ili nova projekcija bi je izneli.
- **HTTP endpoint za čitanje ključa za nastavnika:** odbačeno; nastavnik ključ unosi, a evaluator ga čita u procesu. Bez endpointa nema ni rizika keširanja.

## Posledice

- Objava mora da proveri da li ključ pokriva sve zadatke, ali bez čitanja odgovora: zato postoji uzak ugovor `IEvaluatorKeyCoverage`, koji vraća samo ID-jeve zadataka.
- Administrator baze i dalje može da pročita tabelu ključa (preostali rizik u modelu pretnji).

## Dokaz

Arhitekturni i refleksioni testovi (`NoController_DependsOnKeyStoreOrReader`, `StudentView_Reflection_ContainsOnlyApprovedPublicProperties`), testovi šeme i stvarnog SQL-a nad PostgreSQL-om (`LabVisibilityPostgresTests`), testovi politike (`EvaluatorKeyAccessTests`, `EvaluatorIdentitySpoofingTests`). Pretnje T1–T6, T10–T13, T19 u [modelu pretnji](../threat-model.md).
