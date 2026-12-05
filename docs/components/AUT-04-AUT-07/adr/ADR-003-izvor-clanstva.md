# ADR-003: Članstvo na kursu iz ACC-02 van Development-a i Testing-a

Datum: 2026-11-30, dopunjeno 2026-12-05. Status: prihvaćeno, na `main` (#318, #346, #464).

## Kontekst

Sve naše politike zavise od uloge korisnika na kursu (`ICourseMembership`). Do sada je postojao samo `InMemoryCourseMembership`, koji se puni u Development-u, pa u produkciji niko nije bio član kursa. Isti ugovor koriste i Labs, LabLocalization i Competencies. ACC-02 (tim 10) objavio je `IMembershipReader` (#172), a #299 je dogovorio da on bude jedini izvor članstva.

U Development-u tim za laboratorije pravi `IMembershipReader` nad našim `ICourseMembership` (`DevelopmentLaboratoryMembershipReader`), pa bi adapter nad `IMembershipReader` tamo napravio krug.

## Odluka

1. Van Development-a i Testing-a `ICourseMembership` je `AccCourseMembership`, adapter nad `IMembershipReader`.
2. Mapiranje (#299): `Active` + `Student` → `Student`; `Active` + `Teacher` → `Teacher`; `Assistant`, `Left`, `Suspended`, `Unknown` i nepostojeće članstvo → `None`. Asistent nema pregled nacrta ni ključ dok se ne definiše drugačije.
3. Uloga se čita pri svakom zahtevu, bez keša: uklonjen ili suspendovan član gubi pristup na sledećem zahtevu.
4. Ispad izvora daje `None` (fail-closed); log ne sadrži ID-jeve ni tekst izuzetka. Otkazan zahtev pozivaoca se ne pretvara u `None`. Ugovor `ICourseMembership` koriste i drugi moduli, pa ostaje isti; jasan ishod (`Success(None)` za „nije član“, `membership.unavailable` za nedostupan izvor) daje `AccCourseMembership.GetMembershipAsync` (#323).
5. In-memory članstvo ostaje samo za Development, Testing i unit testove bez host okruženja. Test koji pokreće Production host i sam zadaje članstvo mora eksplicitno da registruje in-memory izvor.

## Razmotrene alternative

- **Adapter u svim okruženjima:** odbačeno zbog kruga sa `DevelopmentLaboratoryMembershipReader` u Development-u.
- **Konfiguraciona zastavica za izbor izvora:** odbačeno; pogrešna vrednost u produkciji bi tiho vratila stub. Izbor po okruženju nema podrazumevanu vrednost koja otvara pristup.
- **Keš uloga:** odbačeno; uklonjen član bi zadržao pristup do isteka keša.

## Posledice

- Development i produkcija koriste različite izvore; zajednički probni podaci dolaze u fazi 3 iz #299.
- Svaki zahtev čita članstvo iz ACC-02, što je dodatni upit po zahtevu.

## Dokaz

`AccCourseMembershipTests` (mapiranje, ispad izvora, `GetMembershipAsync_*`, izbor po okruženju, tok kroz politiku ključa u Production-u), `AccCourseMembershipHttpTests` (#346), `LabLocalizationHttpTests`. Pretnje T16 i T28 u [modelu pretnji](../threat-model.md).
