using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Team21.Acc.Infrastructure.Courses.Data.Migrations;

[DbContext(typeof(CoursesDbContext))]
[Migration("20261201235900_AddCourseEnrollmentLock")]
public sealed class AddCourseEnrollmentLock : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION courses.lock_course_for_enrollment(pg_catalog.uuid)
            RETURNS pg_catalog.text
            LANGUAGE sql VOLATILE SECURITY DEFINER
            SET search_path = pg_catalog, pg_temp
            AS $function$
                SELECT CASE WHEN NOT course."IsDeleted" THEN course."Status" END
                FROM courses."Courses" AS course
                WHERE course."Id" = $1
                FOR SHARE OF course
            $function$;

            REVOKE EXECUTE ON FUNCTION courses.lock_course_for_enrollment(pg_catalog.uuid) FROM PUBLIC;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP FUNCTION courses.lock_course_for_enrollment(pg_catalog.uuid)");
    }
}
