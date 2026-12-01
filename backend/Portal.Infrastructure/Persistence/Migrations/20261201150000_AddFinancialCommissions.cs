using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Portal.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261201150000_AddFinancialCommissions")]
public sealed class AddFinancialCommissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("FinancialCommissionPeriods", table => new
        {
            Month = table.Column<DateOnly>(type: "date", nullable: false),
            Version = table.Column<Guid>(type: "uuid", nullable: false),
            Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
            Data = table.Column<string>(type: "text", nullable: false),
        }, constraints: table => table.PrimaryKey("PK_FinancialCommissionPeriods", period => period.Month));

        migrationBuilder.CreateTable("FinancialCommissionSources", table => new
        {
            Id = table.Column<Guid>(type: "uuid", nullable: false),
            Month = table.Column<DateOnly>(type: "date", nullable: false),
            Name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
            Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
            Content = table.Column<byte[]>(type: "bytea", nullable: false),
            CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
            CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_FinancialCommissionSources", source => source.Id);
            table.ForeignKey("FK_FinancialCommissionSources_Periods_Month", source => source.Month,
                "FinancialCommissionPeriods", "Month", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex("IX_FinancialCommissionSources_Month_Hash", "FinancialCommissionSources",
            ["Month", "Hash"], unique: true);

        migrationBuilder.CreateTable("FinancialCommissionSettlements", table => new
        {
            InvoiceKey = table.Column<string>(type: "character varying(180)", maxLength: 180, nullable: false),
            Month = table.Column<DateOnly>(type: "date", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_FinancialCommissionSettlements", settlement => settlement.InvoiceKey);
            table.ForeignKey("FK_FinancialCommissionSettlements_Periods_Month", settlement => settlement.Month,
                "FinancialCommissionPeriods", "Month", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex("IX_FinancialCommissionSettlements_Month", "FinancialCommissionSettlements", "Month");

        migrationBuilder.Sql("""
            INSERT INTO "Permissions" ("Id", "Code", "Module", "Action", "DisplayName", "IsActive", "CreatedAt", "UpdatedAt")
            SELECT gen_random_uuid(), 'financial.commissions.' || v.action, 'financial.commissions', v.action, v.label, true,
                   CURRENT_TIMESTAMP, CURRENT_TIMESTAMP
            FROM (VALUES ('view', 'Consultar comisiones'), ('prepare', 'Cargar y preparar comisiones'),
                         ('rules', 'Configurar metas y tablas de comisión'), ('approve', 'Aprobar liquidaciones de comisión'),
                         ('export', 'Descargar liquidaciones de comisión')) v(action, label)
            ON CONFLICT ("Code") DO NOTHING;

            INSERT INTO "RolePermissions" ("RoleId", "PermissionId", "AssignedAt", "AssignedByUserId")
            SELECT r."Id", p."Id", CURRENT_TIMESTAMP, NULL::uuid
            FROM "AspNetRoles" r CROSS JOIN "Permissions" p
            WHERE p."Module" = 'financial.commissions' AND r."IsActive" AND
                (r."Name" = 'Superadmin'
                 OR (r."Name" = 'Administrador' AND p."Action" IN ('view', 'rules', 'prepare', 'export'))
                 OR (r."Name" = 'Asistente Contable' AND p."Action" IN ('view', 'prepare', 'export'))
                 OR (r."Name" = 'Jefe Comercial' AND p."Action" IN ('view', 'approve', 'export'))
                 OR (r."Name" IN ('Jefe Financiera', 'Jefatura Financiera') AND p."Action" IN ('view', 'rules', 'export')))
            ON CONFLICT ("RoleId", "PermissionId") DO NOTHING;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM "FinancialCommissionPeriods") THEN
                    RAISE EXCEPTION 'Preserve the saved commission periods before removing their schema';
                END IF;
            END $$;
            DELETE FROM "RolePermissions" WHERE "PermissionId" IN
                (SELECT "Id" FROM "Permissions" WHERE "Module" = 'financial.commissions');
            DELETE FROM "Permissions" WHERE "Module" = 'financial.commissions';
            """);
        migrationBuilder.DropTable("FinancialCommissionSettlements");
        migrationBuilder.DropTable("FinancialCommissionSources");
        migrationBuilder.DropTable("FinancialCommissionPeriods");
    }
}
