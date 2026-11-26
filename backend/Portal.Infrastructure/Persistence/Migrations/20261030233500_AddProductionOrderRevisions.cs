using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Portal.Infrastructure.Persistence.Migrations;

public partial class AddProductionOrderRevisions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(name: "RevisionNumber", table: "CommercialProductionOrders", type: "integer", nullable: false, defaultValue: 1);
        migrationBuilder.AddColumn<int>(name: "RevisionNumber", table: "CommercialExternalProductionDeliveries", type: "integer", nullable: false, defaultValue: 1);
        migrationBuilder.DropIndex(name: "IX_CommercialExternalProductionDeliveries_ProductionOrderId", table: "CommercialExternalProductionDeliveries");
        migrationBuilder.CreateIndex(name: "IX_ExternalDelivery_Order_Revision", table: "CommercialExternalProductionDeliveries", columns: new[] { "ProductionOrderId", "RevisionNumber" }, unique: true);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM "CommercialProductionOrders" WHERE "RevisionNumber" > 1)
                    OR EXISTS (SELECT 1 FROM "CommercialExternalProductionDeliveries" WHERE "RevisionNumber" > 1) THEN
                    RAISE EXCEPTION 'Cannot remove production order revision history. Keep the schema and correct forward.';
                END IF;
            END $$;
            """);
        migrationBuilder.DropIndex(name: "IX_ExternalDelivery_Order_Revision", table: "CommercialExternalProductionDeliveries");
        migrationBuilder.DropColumn(name: "RevisionNumber", table: "CommercialProductionOrders");
        migrationBuilder.DropColumn(name: "RevisionNumber", table: "CommercialExternalProductionDeliveries");
        migrationBuilder.CreateIndex(name: "IX_CommercialExternalProductionDeliveries_ProductionOrderId", table: "CommercialExternalProductionDeliveries", column: "ProductionOrderId", unique: true);
    }
}
