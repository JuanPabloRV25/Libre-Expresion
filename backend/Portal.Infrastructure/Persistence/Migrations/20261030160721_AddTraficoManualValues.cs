using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Portal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTraficoManualValues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ValuesJson",
                table: "CommercialTraficoTrackingEvents",
                type: "text",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "ManualValuesJson",
                table: "CommercialTraficoEntries",
                type: "text",
                nullable: false,
                defaultValue: "{}");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ValuesJson",
                table: "CommercialTraficoTrackingEvents");

            migrationBuilder.DropColumn(
                name: "ManualValuesJson",
                table: "CommercialTraficoEntries");
        }
    }
}
