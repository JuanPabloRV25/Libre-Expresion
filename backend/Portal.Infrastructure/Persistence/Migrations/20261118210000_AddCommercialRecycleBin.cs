using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Portal.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261118210000_AddCommercialRecycleBin")]
public sealed class AddCommercialRecycleBin : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var table in new[] { "CommercialProductionOrders", "CommercialReports" })
        {
            migrationBuilder.AddColumn<DateTimeOffset>("DeletedAt", table, type: "timestamp with time zone", nullable: true);
            migrationBuilder.AddColumn<Guid>("DeletedByUserId", table, type: "uuid", nullable: true);
            migrationBuilder.AddColumn<string>("DeletionReason", table, type: "character varying(500)", maxLength: 500, nullable: true);
            migrationBuilder.CreateIndex("IX_" + table + "_DeletedAt", table, "DeletedAt");
        }
        migrationBuilder.Sql("""
            INSERT INTO "Permissions" ("Id", "Code", "Module", "Action", "DisplayName", "IsActive", "CreatedAt", "UpdatedAt") VALUES
            (gen_random_uuid(), 'commercial.production_orders.delete', 'commercial.production_orders', 'delete', 'Mover órdenes a la papelera (requiere Ver órdenes)', true, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
            (gen_random_uuid(), 'commercial.production_orders.restore', 'commercial.production_orders', 'restore', 'Restaurar órdenes de la papelera (requiere Ver órdenes)', true, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
            (gen_random_uuid(), 'commercial.reports.delete', 'commercial.reports', 'delete', 'Mover informes mensuales a la papelera (requiere Ver reportes)', true, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
            (gen_random_uuid(), 'commercial.reports.restore', 'commercial.reports', 'restore', 'Restaurar informes mensuales (requiere Ver reportes)', true, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
            (gen_random_uuid(), 'commercial.reports.delete_rows', 'commercial.reports', 'delete_rows', 'Mover filas de informes mensuales a la papelera (requiere Ver reportes)', true, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
            (gen_random_uuid(), 'commercial.reports.restore_rows', 'commercial.reports', 'restore_rows', 'Restaurar filas de informes mensuales (requiere Ver reportes)', true, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            ON CONFLICT ("Code") DO NOTHING;

            INSERT INTO "RolePermissions" ("RoleId", "PermissionId", "AssignedAt", "AssignedByUserId")
            SELECT r."Id", p."Id", CURRENT_TIMESTAMP, NULL::uuid
            FROM "AspNetRoles" r CROSS JOIN "Permissions" p
            WHERE r."Name" IN ('Superadmin', 'Administrador') AND p."Code" IN
              ('commercial.production_orders.view', 'commercial.production_orders.delete', 'commercial.production_orders.restore',
               'commercial.reports.view', 'commercial.reports.view_all', 'commercial.reports.delete', 'commercial.reports.restore',
               'commercial.reports.delete_rows', 'commercial.reports.restore_rows')
            ON CONFLICT ("RoleId", "PermissionId") DO NOTHING;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $migration$ BEGIN
              IF EXISTS (SELECT 1 FROM "CommercialProductionOrders" WHERE "DeletedAt" IS NOT NULL)
                OR EXISTS (SELECT 1 FROM "CommercialReports" WHERE "DeletedAt" IS NOT NULL)
                OR EXISTS (SELECT 1 FROM "CommercialReports" WHERE "DataJson"::jsonb ? 'trashedRows') THEN
                RAISE EXCEPTION 'Restore recycle bin entries before removing its schema';
              END IF;
            END $migration$;
            """);
        foreach (var table in new[] { "CommercialProductionOrders", "CommercialReports" })
        {
            migrationBuilder.DropIndex("IX_" + table + "_DeletedAt", table);
            migrationBuilder.DropColumn("DeletedAt", table);
            migrationBuilder.DropColumn("DeletedByUserId", table);
            migrationBuilder.DropColumn("DeletionReason", table);
        }
        // Keep delegated permissions, as with the previous access migration.
    }
}
