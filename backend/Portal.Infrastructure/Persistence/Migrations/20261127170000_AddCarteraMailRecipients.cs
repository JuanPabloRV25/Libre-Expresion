using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Portal.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261127170000_AddCarteraMailRecipients")]
public sealed class AddCarteraMailRecipients : Migration
{
    private const string Table = "FinancialCarteraCommunications";
    private const string CustomerIndex = "IX_FinancialCarteraCommunications_CustomerNit_Status";
    private const string AdvisorIndex = "IX_FinancialCarteraCommunications_AdvisorId_Status";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("CustomerNit", Table, type: "text", nullable: true);
        migrationBuilder.AddColumn<Guid>("AdvisorId", Table, type: "uuid", nullable: true);
        migrationBuilder.AddColumn<string>("AdditionalToJson", Table, type: "text", nullable: true);
        migrationBuilder.CreateIndex(CustomerIndex, Table, ["CustomerNit", "Status"]);
        migrationBuilder.CreateIndex(AdvisorIndex, Table, ["AdvisorId", "Status"]);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM "FinancialCarteraCommunications"
                    WHERE "CustomerNit" IS NOT NULL OR "AdvisorId" IS NOT NULL OR "AdditionalToJson" IS NOT NULL) THEN
                    RAISE EXCEPTION 'Preserve the recorded cartera recipients before removing their schema';
                END IF;
            END $$;
            """);
        migrationBuilder.DropIndex(CustomerIndex, Table);
        migrationBuilder.DropIndex(AdvisorIndex, Table);
        migrationBuilder.DropColumn("CustomerNit", Table);
        migrationBuilder.DropColumn("AdvisorId", Table);
        migrationBuilder.DropColumn("AdditionalToJson", Table);
    }
}
