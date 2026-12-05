-- Tim 10 (ACC-02, ACC-07): probni podaci za demonstraciju upisa i delegacija.
--
-- Pokrece ga scripts/team10/seed.ps1 (psql u Docker kontejneru baze, bez backend-a), a moze i rucno:
--   psql -v ON_ERROR_STOP=1 -U <POSTGRES_USER> -d <POSTGRES_DB> -f scripts/team10/seed.sql
--
-- Pre seed-a moraju da postoje seme i probni nalozi (vidi docs/components/ACC-02-ACC-07-pokretanje.md):
-- identity (probni nalozi), membership (ACC-02/ACC-07) i courses (migracije Tima 21).
--
-- Upisuje samo ono sto nedostaje: postojeci zapisi se ne menjaju i nista se ne brise, pa se moze
-- pokrenuti vise puta. Samo za lokalnu bazu; nikad ga ne pokreci nad deljenom ili produkcionom bazom.

\set ON_ERROR_STOP on

BEGIN;

DO $$
BEGIN
    IF to_regclass('identity.accounts') IS NULL THEN
        RAISE EXCEPTION 'Nema seme identity: pokreni API jednom (uputstvo, korak 5), da Identity napravi probne naloge.';
    END IF;
    IF to_regclass('membership."CourseMembers"') IS NULL THEN
        RAISE EXCEPTION 'Nema tabele membership."CourseMembers": pokreni API jednom (uputstvo, korak 5) sa ConnectionStrings__Membership u .env.';
    END IF;
    IF to_regclass('courses."Courses"') IS NULL THEN
        RAISE EXCEPTION 'Nema tabele courses."Courses": primeni migracije Tima 21 (uputstvo, korak 4).';
    END IF;
    IF (SELECT count(*) FROM identity.accounts
        WHERE id IN ('22222222-2222-2222-2222-222222222222', '44444444-4444-4444-4444-444444444444')) < 2 THEN
        RAISE EXCEPTION 'Nema probnih naloga student@example.com i teacher@example.com: pokreni API jednom sa Seed__DevelopmentPassword u .env.';
    END IF;
END
$$;

-- Kursevi Tima 21: isti ID-jevi, sifre i stanja kao u njihovom Development seed-u (CourseDevelopmentSeed).
-- Dodaju se samo ako ne postoje ni po ID-ju ni po sifri.
INSERT INTO courses."Courses"
    ("Id", "Code", "Name", "Description", "Status", "CreatedAt", "CreatedBy", "IsDeleted", "ArchivedAt", "ArchivedBy")
SELECT v.id, v.code, v.name, v.description, v.status, now(), '00000000-0000-0000-0000-000000000001', false,
       CASE WHEN v.status = 'Archived' THEN now() END,
       CASE WHEN v.status = 'Archived' THEN '00000000-0000-0000-0000-000000000001'::uuid END
FROM (VALUES
    ('21000000-0000-0000-0000-000000000001'::uuid, 'OIB-2026', 'Osnove informacione bezbednosti',
     'Laboratorijske vežbe: kontrola pristupa i analiza bezbednosnih događaja.', 'Active'),
    ('21000000-0000-0000-0000-000000000002'::uuid, 'WEB-2026', 'Bezbednost veb aplikacija',
     'Razvojni kurs za proveru autorizacije i validacije ulaza.', 'Active'),
    ('21000000-0000-0000-0000-000000000003'::uuid, 'OIB-2025', 'OIB — prethodna generacija',
     'Arhivirani testni kurs; postojeća istorija ostaje dostupna.', 'Archived')
) AS v(id, code, name, description, status)
WHERE NOT EXISTS (
    SELECT 1 FROM courses."Courses" c
    WHERE c."Id" = v.id OR (c."Code" = v.code AND NOT c."IsDeleted"));

-- Clanstva (ACC-02): nastavnik teacher@example.com na OIB-2026 i WEB-2026, saradnik student@example.com na
-- WEB-2026 (njemu nastavnik u demonstraciji daje delegaciju). ACC-03 (dodela nastavnika i saradnika) nema
-- vlasnika, pa ovih uloga nema kroz API. Upisuje ih administrator admin@example.com.
-- Clanstvo se dodaje samo ako nalog u tom kursu nema aktivno clanstvo (isti uslov kao jedinstveni indeks).
INSERT INTO membership."CourseMembers"
    ("Id", "CourseId", "AccountId", "Role", "Status", "EnrolledAt", "EnrolledBy")
SELECT gen_random_uuid(), v.course_id, v.account_id, v.role, 'Active', now(), '11111111-1111-1111-1111-111111111111'
FROM (VALUES
    ('21000000-0000-0000-0000-000000000001'::uuid, '44444444-4444-4444-4444-444444444444'::uuid, 'Teacher'),
    ('21000000-0000-0000-0000-000000000002'::uuid, '44444444-4444-4444-4444-444444444444'::uuid, 'Teacher'),
    ('21000000-0000-0000-0000-000000000002'::uuid, '22222222-2222-2222-2222-222222222222'::uuid, 'Assistant')
) AS v(course_id, account_id, role)
WHERE NOT EXISTS (
    SELECT 1 FROM membership."CourseMembers" m
    WHERE m."CourseId" = v.course_id AND m."AccountId" = v.account_id AND m."Status" = 'Active');

COMMIT;
