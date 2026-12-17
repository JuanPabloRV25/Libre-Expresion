using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Portal.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261207192000_UnprotectOperationalRoles")]
public sealed class UnprotectOperationalRoles : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            UPDATE "AspNetRoles"
            SET "IsSystem" = FALSE
            WHERE "IsSystem" AND "NormalizedName" IS DISTINCT FROM 'SUPERADMIN';
            """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The prior per-role flags were not recorded. Preserve the current
        // protection and memberships instead of guessing which roles to lock.
    }
}
