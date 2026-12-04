\set ON_ERROR_STOP on
\getenv course_lock_owner TEAM21_COURSE_LOCK_OWNER
\getenv membership_runtime MEMBERSHIP_RUNTIME_ROLE

-- Run as database deployment administrator after applying the Courses migration.
BEGIN;
SET LOCAL search_path = pg_catalog, pg_temp;

SELECT format('CREATE ROLE %I NOLOGIN NOINHERIT', :'course_lock_owner')
WHERE NOT EXISTS (SELECT 1 FROM pg_catalog.pg_roles WHERE rolname = :'course_lock_owner')
  AND :'course_lock_owner' <> :'membership_runtime'
\gexec

SELECT EXISTS (
    SELECT 1
    FROM pg_catalog.pg_roles AS owner, pg_catalog.pg_roles AS runtime
    WHERE owner.rolname = :'course_lock_owner'
      AND runtime.rolname = :'membership_runtime'
      AND owner.oid <> runtime.oid
      AND NOT (owner.rolcanlogin OR owner.rolsuper OR owner.rolinherit OR owner.rolcreatedb
          OR owner.rolcreaterole OR owner.rolreplication OR owner.rolbypassrls)
      AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members
          WHERE member = owner.oid OR roleid = owner.oid)
      AND NOT pg_catalog.has_schema_privilege(owner.oid, 'courses', 'CREATE')
      AND NOT pg_catalog.has_table_privilege(owner.oid, 'courses."Courses"',
          'SELECT, UPDATE, INSERT, DELETE, TRUNCATE, REFERENCES, TRIGGER, MAINTAIN')
      AND NOT EXISTS (
          SELECT 1
          FROM pg_catalog.pg_attribute AS col
          WHERE col.attrelid = 'courses."Courses"'::pg_catalog.regclass
            AND col.attnum > 0 AND NOT col.attisdropped
            AND (
                (col.attname NOT IN ('Id', 'Status', 'IsDeleted')
                    AND pg_catalog.has_column_privilege(owner.oid, col.attrelid, col.attnum, 'SELECT'))
                OR (col.attname <> 'Id'
                    AND pg_catalog.has_column_privilege(owner.oid, col.attrelid, col.attnum, 'UPDATE'))
                OR pg_catalog.has_column_privilege(owner.oid, col.attrelid, col.attnum,
                    'INSERT, REFERENCES, SELECT WITH GRANT OPTION, UPDATE WITH GRANT OPTION')
            )
      )
      -- EXECUTE is for one runtime identity. Reject all inbound membership, including
      -- ADMIN-only grants, so no direct or transitive membership can expose it.
      AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members WHERE roleid = runtime.oid)
      AND NOT EXISTS (
          SELECT 1
          FROM pg_catalog.pg_roles AS candidate
          WHERE (candidate.oid = runtime.oid OR pg_catalog.pg_has_role(runtime.oid, candidate.oid, 'SET'))
            AND (
                candidate.rolsuper OR candidate.rolcreaterole OR candidate.rolreplication OR candidate.rolbypassrls
                OR pg_catalog.has_any_column_privilege(candidate.oid, 'courses."Courses"', 'UPDATE')
                OR pg_catalog.has_schema_privilege(candidate.oid, 'courses', 'CREATE')
                OR EXISTS (
                    SELECT 1 FROM pg_catalog.pg_auth_members AS grant_info
                    WHERE grant_info.admin_option
                      AND pg_catalog.pg_has_role(candidate.oid, grant_info.member, 'USAGE')
                )
            )
      )
      AND NOT EXISTS (
          SELECT 1
          FROM pg_catalog.pg_proc AS function_info
          CROSS JOIN LATERAL pg_catalog.aclexplode(
              COALESCE(function_info.proacl, pg_catalog.acldefault('f', function_info.proowner))) AS grant_info
          WHERE function_info.oid = 'courses.lock_course_for_enrollment(pg_catalog.uuid)'::pg_catalog.regprocedure
            AND grant_info.privilege_type = 'EXECUTE'
            AND (
                function_info.proowner = runtime.oid
                OR grant_info.grantee NOT IN (function_info.proowner, runtime.oid)
                OR (grant_info.grantee = runtime.oid AND grant_info.is_grantable)
            )
      )
) AS safe_roles
\gset

\if :safe_roles
\else
    \echo 'Invalid course lock owner or Membership runtime privileges.'
    SELECT 1 / 0;
\endif

GRANT USAGE, CREATE ON SCHEMA courses TO :"course_lock_owner";
GRANT SELECT ("Id", "Status", "IsDeleted"), UPDATE ("Id")
    ON TABLE courses."Courses" TO :"course_lock_owner";
ALTER FUNCTION courses.lock_course_for_enrollment(pg_catalog.uuid) OWNER TO :"course_lock_owner";
REVOKE CREATE ON SCHEMA courses FROM :"course_lock_owner";
REVOKE EXECUTE ON FUNCTION courses.lock_course_for_enrollment(pg_catalog.uuid) FROM PUBLIC;

GRANT USAGE ON SCHEMA courses TO :"membership_runtime";
GRANT EXECUTE ON FUNCTION courses.lock_course_for_enrollment(pg_catalog.uuid) TO :"membership_runtime";

COMMIT;
