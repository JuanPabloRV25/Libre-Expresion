using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Portal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCommercialTrafico : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CommercialTraficoBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    FileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    OriginalBytes = table.Column<byte[]>(type: "bytea", nullable: false),
                    RowsJson = table.Column<string>(type: "text", nullable: false),
                    PreviewJson = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    IgnoredRows = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AppliedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommercialTraficoBatches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CommercialTraficoEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Op = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IsTracked = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    IngressDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Observation = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    Client = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Reference = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Executive = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    SourcesJson = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommercialTraficoEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CommercialTraficoTrackingEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    IngressDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Observation = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommercialTraficoTrackingEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CommercialTraficoTrackingEvents_CommercialTraficoEntries_En~",
                        column: x => x.EntryId,
                        principalTable: "CommercialTraficoEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CommercialTraficoBatches_OwnerUserId_Kind_Sha256",
                table: "CommercialTraficoBatches",
                columns: new[] { "OwnerUserId", "Kind", "Sha256" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommercialTraficoEntries_IsTracked_Status_IngressDate",
                table: "CommercialTraficoEntries",
                columns: new[] { "IsTracked", "Status", "IngressDate" });

            migrationBuilder.CreateIndex(
                name: "IX_CommercialTraficoEntries_IsTracked_UpdatedAt",
                table: "CommercialTraficoEntries",
                columns: new[] { "IsTracked", "UpdatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CommercialTraficoEntries_Op",
                table: "CommercialTraficoEntries",
                column: "Op",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommercialTraficoTrackingEvents_EntryId_OccurredAt",
                table: "CommercialTraficoTrackingEvents",
                columns: new[] { "EntryId", "OccurredAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CommercialTraficoBatches");

            migrationBuilder.DropTable(
                name: "CommercialTraficoTrackingEvents");

            migrationBuilder.DropTable(
                name: "CommercialTraficoEntries");
        }
    }
}
