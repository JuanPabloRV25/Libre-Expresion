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
}
