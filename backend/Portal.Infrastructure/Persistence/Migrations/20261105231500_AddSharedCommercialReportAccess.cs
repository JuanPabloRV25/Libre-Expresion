using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Portal.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261105231500_AddSharedCommercialReportAccess")]
public sealed class AddSharedCommercialReportAccess : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CommercialReportWorkspaces",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false),
                CustodianUserId = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CommercialReportWorkspaces", w => w.Id);
                table.CheckConstraint("CK_CommercialReportWorkspaces_Shared", "\"Id\" = 1");
                table.ForeignKey("FK_CommercialReportWorkspaces_AspNetUsers_CustodianUserId", w => w.CustodianUserId,
                    "AspNetUsers", "Id", onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.CreateIndex("IX_CommercialReportWorkspaces_CustodianUserId", "CommercialReportWorkspaces", "CustodianUserId");
        migrationBuilder.Sql("""
            DO $migration$
            BEGIN
              IF (SELECT count(DISTINCT "OwnerUserId") FROM "CommercialReportSources" WHERE "Kind" = 'legacy-control') > 1 THEN
                RAISE EXCEPTION 'Multiple Control custodians: review the shared workspace before migration';
              END IF;
            END $migration$;
            INSERT INTO "CommercialReportWorkspaces" ("Id", "CustodianUserId")
            SELECT 1, "OwnerUserId" FROM "CommercialReportSources"
            WHERE "Kind" = 'legacy-control' GROUP BY "OwnerUserId";

            INSERT INTO "Permissions" ("Id", "Code", "Module", "Action", "DisplayName", "IsActive", "CreatedAt", "UpdatedAt")
            VALUES
            (gen_random_uuid(), 'commercial.reports.view_all', 'commercial.reports', 'view_all', 'Consultar todos los informes y las metas compartidas de Comercial (requiere Ver reportes)', true, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
            (gen_random_uuid(), 'commercial.reports.edit_all', 'commercial.reports', 'edit_all', 'Editar informes y Control compartidos (requiere Ver todos y Preparar reportes)', true, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
            (gen_random_uuid(), 'commercial.reports.manage_targets', 'commercial.reports', 'manage_targets', 'Gestionar metas generales y por asesor de cada mes (requiere Ver reportes y Ver todos para metas compartidas)', true, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            ON CONFLICT ("Code") DO NOTHING;

            INSERT INTO "RolePermissions" ("RoleId", "PermissionId", "AssignedAt", "AssignedByUserId")
            SELECT DISTINCT rp."RoleId", added."Id", CURRENT_TIMESTAMP, NULL::uuid
            FROM "RolePermissions" rp
            JOIN "Permissions" old ON old."Id" = rp."PermissionId" AND old."IsActive"
            JOIN "Permissions" added ON
              (old."Code" = 'commercial.reports.view' AND added."Code" = 'commercial.reports.view_all') OR
              (old."Code" = 'commercial.reports.edit' AND added."Code" = 'commercial.reports.edit_all'
                AND EXISTS (SELECT 1 FROM "RolePermissions" rpv JOIN "Permissions" pv ON pv."Id" = rpv."PermissionId"
                  WHERE rpv."RoleId" = rp."RoleId" AND pv."Code" = 'commercial.reports.view' AND pv."IsActive"))
            ON CONFLICT ("RoleId", "PermissionId") DO NOTHING;

            INSERT INTO "RolePermissions" ("RoleId", "PermissionId", "AssignedAt", "AssignedByUserId")
            SELECT r."Id", p."Id", CURRENT_TIMESTAMP, NULL::uuid
            FROM "AspNetRoles" r CROSS JOIN "Permissions" p
            WHERE r."Name" = 'Superadmin' AND p."Code" IN
              ('commercial.reports.view_all', 'commercial.reports.edit_all', 'commercial.reports.manage_targets')
            ON CONFLICT ("RoleId", "PermissionId") DO NOTHING;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Preserve the catalogue and delegated permissions for audit/compatible
        // redeployment. Removing these cannot be inferred safely after delegation.
        migrationBuilder.DropTable("CommercialReportWorkspaces");
    }
}
