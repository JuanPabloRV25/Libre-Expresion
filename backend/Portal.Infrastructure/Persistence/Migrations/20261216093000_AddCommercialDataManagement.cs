using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Portal.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261216093000_AddCommercialDataManagement")]
public sealed class AddCommercialDataManagement : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            INSERT INTO "Permissions" ("Id", "Code", "Module", "Action", "DisplayName", "IsActive", "CreatedAt", "UpdatedAt")
            VALUES (gen_random_uuid(), 'commercial.reports.manage_data', 'commercial.reports', 'manage_data',
                    'Gestionar datos de Comercial (crear, editar y mover OP, informes mensuales y filas a la papelera)', TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            ON CONFLICT ("Code") DO NOTHING;

            INSERT INTO "RolePermissions" ("RoleId", "PermissionId", "AssignedAt", "AssignedByUserId")
            SELECT r."Id", p."Id", CURRENT_TIMESTAMP, NULL::uuid
            FROM "AspNetRoles" r CROSS JOIN "Permissions" p
            WHERE p."Code" = 'commercial.reports.manage_data' AND p."IsActive"
              AND r."Name" = 'Superadmin' AND r."IsSystem"
            ON CONFLICT ("RoleId", "PermissionId") DO NOTHING;
            """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // As with recycle bin permissions, preserve independently delegated grants.
        // The previous runtime does not expand this code into effective actions.
    }
}
