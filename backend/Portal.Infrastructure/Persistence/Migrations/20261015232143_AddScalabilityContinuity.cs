using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Portal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddScalabilityContinuity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "HistorySnapshotId",
                table: "CommercialRmfcReports",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MetadataVersion",
                table: "CommercialRmfcReports",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TotalPending",
                table: "CommercialRmfcReports",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TotalRows",
                table: "CommercialRmfcReports",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "HistorySnapshotId",
                table: "CommercialReports",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MetadataVersion",
                table: "CommercialReports",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "PreparationIdentity",
                table: "CommercialReports",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TotalPending",
                table: "CommercialReports",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TotalRows",
                table: "CommercialReports",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "BusinessIdentityKey",
                table: "CommercialOpReportRecords",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "FullRowKey",
                table: "CommercialOpReportRecords",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "NumberIdentity",
                table: "CommercialOpReportRecords",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "PreviousRecordId",
                table: "CommercialOpReportRecords",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProjectionVersion",
                table: "CommercialOpReportRecords",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ReferencePairKey",
                table: "CommercialOpReportRecords",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "RegistryId",
                table: "CommercialOpReportRecords",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RegistryVersion",
                table: "CommercialOpReportRecords",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SearchKey",
                table: "CommercialOpReportRecords",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "SupersededById",
                table: "CommercialOpReportRecords",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CommercialHistorySnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    FormatVersion = table.Column<int>(type: "integer", nullable: false),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RowCount = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommercialHistorySnapshots", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CommercialReportJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestKey = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CommandHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OriginalFileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    InputContent = table.Column<byte[]>(type: "bytea", nullable: false),
                    ReportId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReportVersion = table.Column<int>(type: "integer", nullable: true),
                    ResultReportId = table.Column<Guid>(type: "uuid", nullable: true),
                    Message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ResultContent = table.Column<byte[]>(type: "bytea", nullable: true),
                    ResultFileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    Error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    OwnerSecurityStampHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ActiveRolesJson = table.Column<string>(type: "text", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LeaseToken = table.Column<Guid>(type: "uuid", nullable: true),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CancellationRequested = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommercialReportJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CommercialReportJobs_AspNetUsers_OwnerUserId",
                        column: x => x.OwnerUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CommercialHistorySnapshotEntries",
                columns: table => new
                {
                    SnapshotId = table.Column<Guid>(type: "uuid", nullable: false),
                    EntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    SearchKey = table.Column<string>(type: "text", nullable: false),
                    DataJson = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommercialHistorySnapshotEntries", x => new { x.SnapshotId, x.EntryId });
                    table.ForeignKey(
                        name: "FK_CommercialHistorySnapshotEntries_CommercialHistorySnapshots~",
                        column: x => x.SnapshotId,
                        principalTable: "CommercialHistorySnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CommercialRmfcReports_HistorySnapshotId",
                table: "CommercialRmfcReports",
                column: "HistorySnapshotId");

            migrationBuilder.CreateIndex(
                name: "IX_CommercialReports_HistorySnapshotId",
                table: "CommercialReports",
                column: "HistorySnapshotId");

            migrationBuilder.CreateIndex(
                name: "IX_CommercialReports_OwnerUserId_PreparationIdentity",
                table: "CommercialReports",
                columns: new[] { "OwnerUserId", "PreparationIdentity" },
                unique: true,
                filter: "\"PreparationIdentity\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CommercialOpReportRecords_CapturedAt_Id",
                table: "CommercialOpReportRecords",
                columns: new[] { "CapturedAt", "Id" },
                filter: "\"SupersededById\" IS NULL AND \"ProjectionVersion\" = 1");

            migrationBuilder.CreateIndex(
                name: "IX_CommercialOpReportRecords_FullRowKey",
                table: "CommercialOpReportRecords",
                column: "FullRowKey",
                filter: "\"SupersededById\" IS NULL AND \"ProjectionVersion\" = 1");

            migrationBuilder.CreateIndex(
                name: "IX_CommercialOpReportRecords_NumberIdentity",
                table: "CommercialOpReportRecords",
                column: "NumberIdentity",
                filter: "\"SupersededById\" IS NULL AND \"ProjectionVersion\" = 1");

            migrationBuilder.CreateIndex(
                name: "IX_CommercialOpReportRecords_ReferencePairKey",
                table: "CommercialOpReportRecords",
                column: "ReferencePairKey",
                filter: "\"SupersededById\" IS NULL AND \"ProjectionVersion\" = 1");

            migrationBuilder.CreateIndex(
                name: "IX_CommercialOpReportRecords_RegistryId_RegistryVersion",
                table: "CommercialOpReportRecords",
                columns: new[] { "RegistryId", "RegistryVersion" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommercialOpReportRecords_RegistryId_SupersededById",
                table: "CommercialOpReportRecords",
                columns: new[] { "RegistryId", "SupersededById" });

            migrationBuilder.CreateIndex(
                name: "IX_CommercialHistorySnapshotEntries_SnapshotId_Position",
                table: "CommercialHistorySnapshotEntries",
                columns: new[] { "SnapshotId", "Position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommercialHistorySnapshots_Kind_FormatVersion_Fingerprint",
                table: "CommercialHistorySnapshots",
                columns: new[] { "Kind", "FormatVersion", "Fingerprint" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommercialReportJobs_OwnerUserId_CreatedAt",
                table: "CommercialReportJobs",
                columns: new[] { "OwnerUserId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CommercialReportJobs_OwnerUserId_RequestKey",
                table: "CommercialReportJobs",
                columns: new[] { "OwnerUserId", "RequestKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommercialReportJobs_Status_NextAttemptAt_CreatedAt",
                table: "CommercialReportJobs",
                columns: new[] { "Status", "NextAttemptAt", "CreatedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_CommercialReports_CommercialHistorySnapshots_HistorySnapsho~",
                table: "CommercialReports",
                column: "HistorySnapshotId",
                principalTable: "CommercialHistorySnapshots",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CommercialRmfcReports_CommercialHistorySnapshots_HistorySna~",
                table: "CommercialRmfcReports",
                column: "HistorySnapshotId",
                principalTable: "CommercialHistorySnapshots",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CommercialReports_CommercialHistorySnapshots_HistorySnapsho~",
                table: "CommercialReports");

            migrationBuilder.DropForeignKey(
                name: "FK_CommercialRmfcReports_CommercialHistorySnapshots_HistorySna~",
                table: "CommercialRmfcReports");

            migrationBuilder.DropTable(
                name: "CommercialHistorySnapshotEntries");

            migrationBuilder.DropTable(
                name: "CommercialReportJobs");

            migrationBuilder.DropTable(
                name: "CommercialHistorySnapshots");

            migrationBuilder.DropIndex(
                name: "IX_CommercialRmfcReports_HistorySnapshotId",
                table: "CommercialRmfcReports");

            migrationBuilder.DropIndex(
                name: "IX_CommercialReports_HistorySnapshotId",
                table: "CommercialReports");

            migrationBuilder.DropIndex(
                name: "IX_CommercialReports_OwnerUserId_PreparationIdentity",
                table: "CommercialReports");

            migrationBuilder.DropIndex(
                name: "IX_CommercialOpReportRecords_CapturedAt_Id",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropIndex(
                name: "IX_CommercialOpReportRecords_FullRowKey",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropIndex(
                name: "IX_CommercialOpReportRecords_NumberIdentity",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropIndex(
                name: "IX_CommercialOpReportRecords_ReferencePairKey",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropIndex(
                name: "IX_CommercialOpReportRecords_RegistryId_RegistryVersion",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropIndex(
                name: "IX_CommercialOpReportRecords_RegistryId_SupersededById",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropColumn(
                name: "HistorySnapshotId",
                table: "CommercialRmfcReports");

            migrationBuilder.DropColumn(
                name: "MetadataVersion",
                table: "CommercialRmfcReports");

            migrationBuilder.DropColumn(
                name: "TotalPending",
                table: "CommercialRmfcReports");

            migrationBuilder.DropColumn(
                name: "TotalRows",
                table: "CommercialRmfcReports");

            migrationBuilder.DropColumn(
                name: "HistorySnapshotId",
                table: "CommercialReports");

            migrationBuilder.DropColumn(
                name: "MetadataVersion",
                table: "CommercialReports");

            migrationBuilder.DropColumn(
                name: "PreparationIdentity",
                table: "CommercialReports");

            migrationBuilder.DropColumn(
                name: "TotalPending",
                table: "CommercialReports");

            migrationBuilder.DropColumn(
                name: "TotalRows",
                table: "CommercialReports");

            migrationBuilder.DropColumn(
                name: "BusinessIdentityKey",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropColumn(
                name: "FullRowKey",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropColumn(
                name: "NumberIdentity",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropColumn(
                name: "PreviousRecordId",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropColumn(
                name: "ProjectionVersion",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropColumn(
                name: "ReferencePairKey",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropColumn(
                name: "RegistryId",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropColumn(
                name: "RegistryVersion",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropColumn(
                name: "SearchKey",
                table: "CommercialOpReportRecords");

            migrationBuilder.DropColumn(
                name: "SupersededById",
                table: "CommercialOpReportRecords");
        }
    }
}
