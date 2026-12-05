-- Tim 14 (LAB-07): demo podaci za prikaz laboratorije na srpskom i engleskom na pravom serveru.
--
-- Pokrece ga scripts/lab07/seed.ps1 (psql u Docker kontejneru baze, bez backend-a), a moze i rucno:
--   psql -v ON_ERROR_STOP=1 -U <POSTGRES_USER> -d <POSTGRES_DB> -f scripts/lab07/seed.sql
--
-- Upisuje za demo laboratoriju 77777777-... (LAB-01 Development demo, nastavnik teacher@example.com,
-- demo kurs aaaaaaaa-...):
--   1. politiku objave demo kursa (nezavisno odobrenje, ista kao CoursePublishPolicyDemoSeed);
--   2. REV dozvole: autor teacher@example.com pravi, cita i predaje revizije; admin@example.com (1111...,
--      takodje nastavnik demo kursa) odobrava, jer kurs ne dozvoljava da autor sam objavi;
--   3. objavljenu reviziju (REV broj, nepromenljiv snapshot, evaluator event-set-v1) sa srpskim tekstom;
--   4. engleski prevod te revizije (lab_localization.translations);
--   5. jedan nacrt bez prevoda, da se prevod doda uzivo kroz ekran (TranslationForm);
--   6. objavljen javni sadrzaj u lab_visibility, bez kog student ne vidi LAB-07 sadrzaj.
--
-- Objavljena revizija ima isti oblik kao posle REV toka (submit pa approve): status Published, RowVersion 3,
-- dve operacije, odluka recenzenta i snapshot ciji SHA-256 je ContentHash revizije.
--
-- Upisuje samo ono sto nedostaje: postojeci zapisi se ne menjaju i nista se ne brise, pa se moze pokrenuti
-- vise puta. Samo za lokalnu bazu; nikad ga ne pokreci nad deljenom ili produkcionom bazom.

\set ON_ERROR_STOP on

BEGIN;

DO $$
BEGIN
    IF to_regclass('laboratories."LabRevisions"') IS NULL OR to_regclass('laboratories."ReviewOperations"') IS NULL
       OR to_regclass('laboratories."ReviewDefinitions"') IS NULL THEN
        RAISE EXCEPTION 'Nema REV tabela (sema laboratories): primeni REV migracije (scripts/lab07/seed.ps1 to radi sam).';
    END IF;
    IF to_regclass('lab_localization.translations') IS NULL THEN
        RAISE EXCEPTION 'Nema tabele lab_localization.translations: primeni LAB-07 migraciju (scripts/lab07/seed.ps1 to radi sam).';
    END IF;
    IF to_regclass('lab_visibility.lab_public_content') IS NULL THEN
        RAISE EXCEPTION 'Nema tabele lab_visibility.lab_public_content: primeni LabVisibility migraciju (scripts/lab07/seed.ps1 to radi sam).';
    END IF;
END
$$;

DO $$
DECLARE
    lab        constant uuid := '77777777-7777-7777-7777-777777777777';
    course     constant uuid := 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
    author     constant uuid := '44444444-4444-4444-4444-444444444444'; -- teacher@example.com
    reviewer   constant uuid := '11111111-1111-1111-1111-111111111111'; -- admin@example.com, nastavnik demo kursa
    published  constant uuid := '07070707-0000-4000-8000-000000000001';
    draft      constant uuid := '07070707-0000-4000-8000-000000000002';
    submit_op  constant uuid := '07070707-0000-4000-8000-000000000011';
    approve_op constant uuid := '07070707-0000-4000-8000-000000000012';
    seeded_at  constant timestamptz := '2026-12-05T09:00:00Z';
    -- Definicija revizije (PublicationDefinition, JSON kao u REV-u). Srpski tekst: title -> naslov,
    -- goal -> opis, question -> uputstvo. Evaluator i dogadjaji su isti za oba jezika.
    snapshot   constant bytea := convert_to(
        '{"type":"LogAnalysis","title":"Analiza neuspešnih prijava",'
        || '"goal":"Pregledaj dnevnik prijava i pronađi pokušaje pogađanja lozinke.",'
        || '"events":['
        || '{"id":"evt-1","timestamp":"2026-12-01T08:00:00+00:00","message":"Uspešna prijava: student@example.com"},'
        || '{"id":"evt-2","timestamp":"2026-12-01T08:05:00+00:00","message":"Neuspešna prijava: teacher@example.com"},'
        || '{"id":"evt-3","timestamp":"2026-12-01T08:05:20+00:00","message":"Neuspešna prijava: teacher@example.com"},'
        || '{"id":"evt-4","timestamp":"2026-12-01T08:06:00+00:00","message":"Odjava: student@example.com"}],'
        || '"question":"Koji događaji pokazuju neuspešne pokušaje prijave?",'
        || '"evaluator":{"kind":"event-set","version":1,"expectedEventIds":["evt-2","evt-3"]}}',
        'UTF8');
    draft_body constant bytea := convert_to(
        '{"type":"LogAnalysis","title":"Analiza neuspešnih prijava (dopuna)",'
        || '"goal":"Pregledaj dnevnik prijava i pronađi pokušaje pogađanja lozinke posle zaključavanja naloga.",'
        || '"events":['
        || '{"id":"evt-1","timestamp":"2026-12-02T08:00:00+00:00","message":"Nalog teacher@example.com je zaključan"},'
        || '{"id":"evt-2","timestamp":"2026-12-02T08:01:00+00:00","message":"Neuspešna prijava: teacher@example.com"}],'
        || '"question":"Koji pokušaj prijave je stigao posle zaključavanja?",'
        || '"evaluator":{"kind":"event-set","version":1,"expectedEventIds":["evt-2"]}}',
        'UTF8');
    snapshot_hash constant text := encode(sha256(snapshot), 'hex');
    draft_hash    constant text := encode(sha256(draft_body), 'hex');
    next_number int;
BEGIN
    -- 1. Politika objave demo kursa: ista vrednost kao CoursePublishPolicyDemoSeed (nezavisno odobrenje).
    INSERT INTO laboratories."CoursePublishPolicies" ("CourseId", "RequiresIndependentApproval")
    VALUES (course, TRUE)
    ON CONFLICT ("CourseId") DO NOTHING;

    -- 2. REV dozvole, ako postoji sema revision_security (migracija REV autorizacije).
    IF to_regclass('revision_security."CoursePermissions"') IS NOT NULL THEN
        INSERT INTO revision_security."CoursePermissions" ("UserId", "CourseId", "Action", "IsActive", "ExpiresAt")
        SELECT v.user_id, course, v.action, TRUE, NULL
        FROM (VALUES
            (author, 'revision.create'), (author, 'revision.read'), (author, 'revision.mine'),
            (author, 'revision.submit'),
            (reviewer, 'revision.read'), (reviewer, 'revision.pending.reviews'),
            (reviewer, 'revision.approve'), (reviewer, 'revision.return')
        ) AS v(user_id, action)
        ON CONFLICT ("UserId", "CourseId", "Action") DO NOTHING;
    ELSE
        RAISE NOTICE 'Nema seme revision_security: REV dozvole nisu upisane (prikaz sr/en radi i bez njih).';
    END IF;

    -- 3. Objavljena revizija: dodaje se samo ako je jos nema.
    IF NOT EXISTS (SELECT 1 FROM laboratories."LabRevisions" WHERE "Id" = published) THEN
        SELECT COALESCE(MAX("Number"), 0) + 1 INTO next_number
        FROM laboratories."ReviewOperations" WHERE "LaboratoryId" = lab;

        INSERT INTO laboratories."LabRevisions" ("Id", "CourseId", "AuthorId", "Status", "ContentHash", "RowVersion")
        VALUES (published, course, author, 2, snapshot_hash, 3);
        INSERT INTO laboratories."ReviewDefinitions" ("RevisionId", "LaboratoryId", "Content", "CreatedAt")
        VALUES (published, lab, snapshot, seeded_at);
        INSERT INTO laboratories."ReviewOperations"
            ("RevisionId", "ActorId", "Key", "Id", "Action", "Hash", "Version", "Comment", "At",
             "LaboratoryId", "Number", "Snapshot")
        VALUES
            (published, author, 'lab07-seed-submit', submit_op, 'submit', snapshot_hash, 1, NULL,
             seeded_at + interval '1 minute', NULL, NULL, NULL),
            (published, reviewer, 'lab07-seed-approve', approve_op, 'approve', snapshot_hash, 2,
             'LAB-07 demo: odobreno', seeded_at + interval '2 minutes', lab, next_number, snapshot);
        INSERT INTO laboratories."RevisionDecisions"
            ("Id", "RevisionId", "ReviewerId", "Decision", "DecidedAt", "ContentHash", "RequiresIndependentApproval")
        VALUES (approve_op, published, reviewer, 1, seeded_at + interval '2 minutes', snapshot_hash, TRUE);
        RAISE NOTICE 'Objavljena revizija % (REV broj %) je dodata.', published, next_number;
    ELSE
        RAISE NOTICE 'Objavljena revizija % vec postoji; ne menja se.', published;
    END IF;

    -- 4. Engleski prevod objavljene revizije (srpski tekst je tekst same revizije i ne cuva se ovde).
    INSERT INTO lab_localization.translations
        (revision_id, language, title, description, instructions, created_at)
    VALUES (published, 'en', 'Failed login analysis',
            'Review the login log and find password guessing attempts.',
            'Which events show failed login attempts?', seeded_at + interval '30 seconds')
    ON CONFLICT (revision_id, language) DO NOTHING;

    -- 5. Nacrt bez prevoda: na njemu nastavnik uzivo dodaje engleski prevod.
    IF NOT EXISTS (SELECT 1 FROM laboratories."LabRevisions" WHERE "Id" = draft) THEN
        INSERT INTO laboratories."LabRevisions" ("Id", "CourseId", "AuthorId", "Status", "ContentHash", "RowVersion")
        VALUES (draft, course, author, 0, draft_hash, 1);
        INSERT INTO laboratories."ReviewDefinitions" ("RevisionId", "LaboratoryId", "Content", "CreatedAt")
        VALUES (draft, lab, draft_body, seeded_at + interval '3 minutes');
        RAISE NOTICE 'Nacrt % je dodat.', draft;
    END IF;

    -- 6. Vidljivost (AUT-04, Tim 6): student vidi LAB-07 sadrzaj samo kada je javni sadrzaj objavljen.
    INSERT INTO lab_visibility.lab_public_content (lab_id, course_id, author_id, state, title, goal)
    VALUES (lab, course, author, 'Published', 'Analiza neuspešnih prijava',
            'Pregledaj dnevnik prijava i pronađi pokušaje pogađanja lozinke.')
    ON CONFLICT (lab_id) DO NOTHING;
END
$$;

COMMIT;
