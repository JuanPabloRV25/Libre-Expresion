namespace Portal.Domain.Commercial.Reports;

public sealed class CommercialReport
{
    public Guid Id { get; set; }
    public Guid OwnerUserId { get; set; }
    public string Name { get; set; } = "";
    public int Version { get; set; } = 1;
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public string? DeletionReason { get; set; }
    public string DataJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int? LastExportedVersion { get; set; }
    public Guid? HistorySnapshotId { get; set; }
    public CommercialHistorySnapshot? HistorySnapshot { get; set; }
    public string? PreparationIdentity { get; set; }
    public int MetadataVersion { get; set; }
    public int TotalRows { get; set; }
    public int TotalPending { get; set; }
}

public sealed class CommercialReportSource
{
    public Guid Id { get; set; }
    public Guid OwnerUserId { get; set; }
    public Guid? ReportId { get; set; }
    public string Kind { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public byte[] OriginalBytes { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ProductionOrderReportRecord
{
    public Guid Id { get; set; }
    public Guid? ProductionOrderId { get; set; }
    public int? OrderVersion { get; set; }
    public Guid? SourceId { get; set; }
    public int? SourceRow { get; set; }
    public string Number { get; set; } = "";
    public string Code { get; set; } = "";
    public string Client { get; set; } = "";
    public string Product { get; set; } = "";
    public string DataJson { get; set; } = "{}";
    public Guid CapturedByUserId { get; set; }
    public DateTimeOffset CapturedAt { get; set; }

    // Additive query projection. DataJson remains the compatibility payload and
    // concurrency token; all writers refresh this projection when it changes.
    public Guid? RegistryId { get; set; }
    public int? RegistryVersion { get; set; }
    public Guid? PreviousRecordId { get; set; }
    public Guid? SupersededById { get; set; }
    public int ProjectionVersion { get; set; }
    public string NumberIdentity { get; set; } = "";
    public string ReferencePairKey { get; set; } = "";
    public string FullRowKey { get; set; } = "";
    public string BusinessIdentityKey { get; set; } = "";
    public string SearchKey { get; set; } = "";
}

public static class ReportPermissionCodes
{
    public const string View = "commercial.reports.view";
    public const string Edit = "commercial.reports.edit";
    public const string Export = "commercial.reports.export";
    public const string ViewAll = "commercial.reports.view_all";
    public const string EditAll = "commercial.reports.edit_all";
    public const string ManageTargets = "commercial.reports.manage_targets";
    public const string Delete = "commercial.reports.delete";
    public const string Restore = "commercial.reports.restore";
    public const string DeleteRows = "commercial.reports.delete_rows";
    public const string RestoreRows = "commercial.reports.restore_rows";
    public static readonly string[] All = [View, Edit, Export, ViewAll, EditAll, ManageTargets, Delete, Restore, DeleteRows, RestoreRows];
}
