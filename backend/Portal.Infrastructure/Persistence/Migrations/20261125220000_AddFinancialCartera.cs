using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Portal.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261125220000_AddFinancialCartera")]
public sealed class AddFinancialCartera : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("FinancialCarteraCuts", table => new
        {
            Id = table.Column<Guid>(type: "uuid", nullable: false),
            CutDate = table.Column<DateOnly>(type: "date", nullable: false),
            CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
            CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
            SourceName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
            SourceHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
            ResultHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
            Source = table.Column<byte[]>(type: "bytea", nullable: false),
            RowsJson = table.Column<string>(type: "text", nullable: false),
        }, constraints: table => table.PrimaryKey("PK_FinancialCarteraCuts", item => item.Id));
        migrationBuilder.CreateTable("FinancialCarteraAdvisors", table => new
        {
            Id = table.Column<Guid>(type: "uuid", nullable: false),
            Name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
            NameKey = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
            ManagerCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
            IsActive = table.Column<bool>(type: "boolean", nullable: false),
            Version = table.Column<Guid>(type: "uuid", nullable: false),
        }, constraints: table => table.PrimaryKey("PK_FinancialCarteraAdvisors", item => item.Id));
        migrationBuilder.CreateIndex("IX_FinancialCarteraCuts_CutDate_CreatedAt", "FinancialCarteraCuts", ["CutDate", "CreatedAt"]);
        migrationBuilder.CreateIndex("IX_FinancialCarteraCuts_ResultHash", "FinancialCarteraCuts", "ResultHash", unique: true);
        migrationBuilder.CreateIndex("IX_FinancialCarteraAdvisors_NameKey", "FinancialCarteraAdvisors", "NameKey", unique: true);
        migrationBuilder.CreateIndex("IX_FinancialCarteraAdvisors_ManagerCode", "FinancialCarteraAdvisors", "ManagerCode", unique: true);
        migrationBuilder.Sql("""
            INSERT INTO "Permissions" ("Id", "Code", "Module", "Action", "DisplayName", "IsActive", "CreatedAt", "UpdatedAt")
            SELECT gen_random_uuid(), 'financial.cartera.' || v.action, 'financial.cartera', v.action, v.label, true, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP
            FROM (VALUES ('view', 'Consultar cartera'), ('import', 'Cargar y confirmar cortes de cartera'),
                ('export', 'Descargar informes de cartera'), ('advisors', 'Administrar asesores de cartera')) v(action, label)
            ON CONFLICT ("Code") DO NOTHING;

            INSERT INTO "RolePermissions" ("RoleId", "PermissionId", "AssignedAt", "AssignedByUserId")
            SELECT r."Id", p."Id", CURRENT_TIMESTAMP, NULL::uuid
            FROM "AspNetRoles" r CROSS JOIN "Permissions" p
            WHERE r."Name" IN ('Superadmin', 'Administrador') AND p."Module" = 'financial.cartera'
            ON CONFLICT ("RoleId", "PermissionId") DO NOTHING;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM "FinancialCarteraCuts") OR EXISTS (SELECT 1 FROM "FinancialCarteraAdvisors") THEN
                    RAISE EXCEPTION 'Preserve saved cartera data before removing its schema';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable("FinancialCarteraCuts");
        migrationBuilder.DropTable("FinancialCarteraAdvisors");
    }
}
