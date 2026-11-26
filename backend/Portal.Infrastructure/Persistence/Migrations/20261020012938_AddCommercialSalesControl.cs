using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Portal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCommercialSalesControl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CommercialSalesControlBoards",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    SnapshotJson = table.Column<string>(type: "text", nullable: false),
                    SelectionJson = table.Column<string>(type: "text", nullable: false),
                    SourcesJson = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommercialSalesControlBoards", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CommercialSalesControlPreviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    BoardVersion = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SnapshotJson = table.Column<string>(type: "text", nullable: false),
                    RowsJson = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommercialSalesControlPreviews", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CommercialSalesControlEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BoardId = table.Column<Guid>(type: "uuid", nullable: false),
                    Op = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Client = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Reference = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Executive = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Months = table.Column<string>(type: "text", nullable: false),
                    CalculatedJson = table.Column<string>(type: "text", nullable: false),
                    Pending = table.Column<decimal>(type: "numeric", nullable: true),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Observation = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    ForecastJson = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommercialSalesControlEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CommercialSalesControlEntries_CommercialSalesControlBoards_~",
                        column: x => x.BoardId,
                        principalTable: "CommercialSalesControlBoards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CommercialSalesControlEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Observation = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    ForecastJson = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommercialSalesControlEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CommercialSalesControlEvents_CommercialSalesControlEntries_~",
                        column: x => x.EntryId,
                        principalTable: "CommercialSalesControlEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CommercialSalesControlBoards_OwnerUserId",
                table: "CommercialSalesControlBoards",
                column: "OwnerUserId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommercialSalesControlEntries_BoardId_Op",
                table: "CommercialSalesControlEntries",
                columns: new[] { "BoardId", "Op" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommercialSalesControlEntries_BoardId_Status",
                table: "CommercialSalesControlEntries",
                columns: new[] { "BoardId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_CommercialSalesControlEvents_EntryId_OccurredAt",
                table: "CommercialSalesControlEvents",
                columns: new[] { "EntryId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CommercialSalesControlPreviews_OwnerUserId_CreatedAt",
                table: "CommercialSalesControlPreviews",
                columns: new[] { "OwnerUserId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CommercialSalesControlEvents");

            migrationBuilder.DropTable(
                name: "CommercialSalesControlPreviews");

            migrationBuilder.DropTable(
                name: "CommercialSalesControlEntries");

            migrationBuilder.DropTable(
                name: "CommercialSalesControlBoards");
        }
    }
}
