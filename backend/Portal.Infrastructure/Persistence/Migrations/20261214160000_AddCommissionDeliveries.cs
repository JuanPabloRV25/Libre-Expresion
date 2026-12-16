using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Portal.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261214160000_AddCommissionDeliveries")]
public sealed class AddCommissionDeliveries : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("FinancialCommissionDeliveries", table => new
        {
            Id = table.Column<Guid>(type: "uuid", nullable: false),
            Month = table.Column<DateOnly>(type: "date", nullable: false),
            RecipientId = table.Column<Guid>(type: "uuid", nullable: false),
            SenderId = table.Column<Guid>(type: "uuid", nullable: false),
            Advisor = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
            SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
            ReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_FinancialCommissionDeliveries", delivery => delivery.Id);
            table.ForeignKey("FK_CommissionDeliveries_Period", delivery => delivery.Month, "FinancialCommissionPeriods", "Month",
                onDelete: ReferentialAction.Restrict);
            table.ForeignKey("FK_CommissionDeliveries_Recipient", delivery => delivery.RecipientId, "AspNetUsers", "Id",
                onDelete: ReferentialAction.Restrict);
            table.ForeignKey("FK_CommissionDeliveries_Sender", delivery => delivery.SenderId, "AspNetUsers", "Id",
                onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex("IX_FinancialCommissionDeliveries_RecipientId_Month",
            "FinancialCommissionDeliveries", new[] { "RecipientId", "Month" }, unique: true);
        migrationBuilder.CreateIndex("IX_FinancialCommissionDeliveries_Month", "FinancialCommissionDeliveries", "Month");
        migrationBuilder.CreateIndex("IX_FinancialCommissionDeliveries_SenderId", "FinancialCommissionDeliveries", "SenderId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM "FinancialCommissionDeliveries") THEN
                    RAISE EXCEPTION 'Preserve the saved commission deliveries before removing their schema';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable("FinancialCommissionDeliveries");
    }
}
