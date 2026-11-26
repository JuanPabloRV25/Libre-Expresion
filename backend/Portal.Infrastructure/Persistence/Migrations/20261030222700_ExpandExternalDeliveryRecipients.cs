using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Portal.Infrastructure.Persistence.Migrations;

public partial class ExpandExternalDeliveryRecipients : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "Recipient",
            table: "CommercialExternalProductionDeliveries",
            type: "text",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(254)",
            oldMaxLength: 254);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Refuse a lossy rollback: PostgreSQL must not truncate a recipient list.
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "CommercialExternalProductionDeliveries" WHERE length("Recipient") > 254) THEN
                    RAISE EXCEPTION 'Recipient lists exceed 254 characters; application rollback must retain the expanded column.';
                END IF;
            END $$;
            """);
        migrationBuilder.AlterColumn<string>(
            name: "Recipient",
            table: "CommercialExternalProductionDeliveries",
            type: "character varying(254)",
            maxLength: 254,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "text");
    }
}
