using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Portal.Infrastructure.Persistence.Migrations;

// Data-only reset of the provisional test catalogue, explicitly authorized by
// the owner. Keep imported OP, sources, observations and previous history.
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261026170000_ResetTraficoTestStatuses")]
public sealed class ResetTraficoTestStatuses : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE "CommercialTraficoEntries"
            SET "Status" = 'PDE PLANEACION', "Version" = "Version" + 1, "UpdatedAt" = CURRENT_TIMESTAMP
            WHERE "Status" IN ('Sin registrar', 'En Proceso', 'OK', 'Anulada');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // A catalogue downgrade cannot infer the previous current status.
        // Preserve data; rollback requires a compatible writer or restoration.
    }
}
