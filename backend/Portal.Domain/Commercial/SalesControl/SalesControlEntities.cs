namespace Portal.Domain.Commercial.SalesControl;

public sealed class SalesControlBoard
{
    public Guid Id { get; set; }
    public Guid OwnerUserId { get; set; }
    public int Version { get; set; } = 1;
    public string SnapshotJson { get; set; } = "{}";
    public string SelectionJson { get; set; } = "{}";
    public string SourcesJson { get; set; } = "[]";
    public DateTimeOffset UpdatedAt { get; set; }
}
public sealed class SalesControlEntry
{
    public Guid Id { get; set; }
    public Guid BoardId { get; set; }
    public string Op { get; set; } = "";
    public int Version { get; set; } = 1;
    public string Client { get; set; } = "";
    public string Reference { get; set; } = "";
    public string Executive { get; set; } = "";
    public string Months { get; set; } = "";
    public string CalculatedJson { get; set; } = "{}";
    public decimal? Pending { get; set; }
    public string Status { get; set; } = "Planta";
    public string Observation { get; set; } = "";
    public string ForecastJson { get; set; } = "[]";
    public DateTimeOffset UpdatedAt { get; set; }
}
public sealed class SalesControlEvent
{
    public Guid Id { get; set; }
    public Guid EntryId { get; set; }
    public Guid ActorUserId { get; set; }
    public int Version { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string Status { get; set; } = "";
    public string Observation { get; set; } = "";
    public string ForecastJson { get; set; } = "[]";
}
public sealed class SalesControlPreview
{
    public Guid Id { get; set; }
    public Guid OwnerUserId { get; set; }
    public int Version { get; set; } = 1;
    public int BoardVersion { get; set; }
    public string State { get; set; } = "Preview";
    public string Fingerprint { get; set; } = "";
    public string SnapshotJson { get; set; } = "{}";
    public string RowsJson { get; set; } = "[]";
    public DateTimeOffset CreatedAt { get; set; }
}
