using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Portal.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261125234000_AddCarteraActivity")]
public sealed class AddCarteraActivity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("FinancialCarteraCommunications", columns => new
        {
            Id = columns.Column<Guid>(type: "uuid", nullable: false),
            CutId = columns.Column<Guid>(type: "uuid", nullable: false),
            ActorId = columns.Column<Guid>(type: "uuid", nullable: false),
            Target = columns.Column<string>(type: "text", nullable: false),
            To = columns.Column<string>(type: "text", nullable: false),
            Copy = columns.Column<string>(type: "text", nullable: true),
            Subject = columns.Column<string>(type: "text", nullable: false),
            Body = columns.Column<string>(type: "text", nullable: false),
            AttachmentsJson = columns.Column<string>(type: "text", nullable: false),
            Status = columns.Column<string>(type: "text", nullable: false),
            StartedAt = columns.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
            CompletedAt = columns.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
        }, constraints: entry =>
        {
            entry.PrimaryKey("PK_FinancialCarteraCommunications", row => row.Id);
            entry.ForeignKey("FK_FinancialCarteraCommunications_FinancialCarteraCuts_CutId", row => row.CutId,
                "FinancialCarteraCuts", "Id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateTable("FinancialCarteraTracking", columns => new
        {
            Id = columns.Column<Guid>(type: "uuid", nullable: false),
            DocumentKey = columns.Column<string>(type: "text", nullable: false),
            PreviousId = columns.Column<Guid>(type: "uuid", nullable: false),
            CutId = columns.Column<Guid>(type: "uuid", nullable: false),
            RowId = columns.Column<int>(type: "integer", nullable: false),
            ActorId = columns.Column<Guid>(type: "uuid", nullable: false),
            Status = columns.Column<string>(type: "text", nullable: false),
            Note = columns.Column<string>(type: "text", nullable: true),
            RecordedAt = columns.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
        }, constraints: entry =>
        {
            entry.PrimaryKey("PK_FinancialCarteraTracking", row => row.Id);
            entry.ForeignKey("FK_FinancialCarteraTracking_FinancialCarteraCuts_CutId", row => row.CutId,
                "FinancialCarteraCuts", "Id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex("IX_FinancialCarteraCommunications_CutId_StartedAt", "FinancialCarteraCommunications", ["CutId", "StartedAt"]);
        migrationBuilder.CreateIndex("IX_FinancialCarteraTracking_CutId", "FinancialCarteraTracking", "CutId");
        migrationBuilder.CreateIndex("IX_FinancialCarteraTracking_DocumentKey_PreviousId", "FinancialCarteraTracking", ["DocumentKey", "PreviousId"], unique: true);
        migrationBuilder.Sql("""
            INSERT INTO "Permissions" ("Id", "Code", "Module", "Action", "DisplayName", "IsActive", "CreatedAt", "UpdatedAt")
            SELECT gen_random_uuid(), 'financial.cartera.' || v.action, 'financial.cartera', v.action, v.label, true, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP
            FROM (VALUES ('communications', 'Enviar y consultar comunicaciones de cartera'),
                ('collections', 'Registrar seguimiento de cobranza')) v(action, label)
            ON CONFLICT ("Code") DO NOTHING;

            INSERT INTO "RolePermissions" ("RoleId", "PermissionId", "AssignedAt", "AssignedByUserId")
            SELECT r."Id", p."Id", CURRENT_TIMESTAMP, NULL::uuid
            FROM "AspNetRoles" r CROSS JOIN "Permissions" p
            WHERE r."Name" IN ('Superadmin','Administrador') AND p."Code" IN
                ('financial.cartera.communications','financial.cartera.collections')
            ON CONFLICT ("RoleId", "PermissionId") DO NOTHING;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM "FinancialCarteraCommunications") OR EXISTS (SELECT 1 FROM "FinancialCarteraTracking") THEN
                    RAISE EXCEPTION 'Preserve the recorded cartera activity before removing its schema';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable("FinancialCarteraCommunications");
        migrationBuilder.DropTable("FinancialCarteraTracking");
    }
}
