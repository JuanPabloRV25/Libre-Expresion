namespace Portal.Domain.Commercial.Rmfc;

// A separate aggregate: preparing an RMFC never modifies a sales report or the OP register.
public sealed class CommercialRmfcReport
{
    public Guid Id { get; set; }
    public Guid OwnerUserId { get; set; }
    public string Name { get; set; } = "";
    public int Version { get; set; } = 1;
    public int RuleVersion { get; set; } = 1;
    public string DataJson { get; set; } = "{}";
    public string OriginalFileName { get; set; } = "";
    public string OriginalSha256 { get; set; } = "";
    public byte[] OriginalBytes { get; set; } = [];
    public string HistoryFingerprint { get; set; } = "";
    public Guid? HistorySnapshotId { get; set; }
    public Portal.Domain.Commercial.Reports.CommercialHistorySnapshot? HistorySnapshot { get; set; }
    public int MetadataVersion { get; set; }
    public int TotalRows { get; set; }
    public int TotalPending { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
