namespace Portal.Domain.Commercial.Trafico;

public sealed class TraficoEntry
{
    public Guid Id { get; set; }
    public string Op { get; set; } = "";
    public bool IsTracked { get; set; }
    public int Version { get; set; } = 1;
    public DateOnly IngressDate { get; set; }
    public string Status { get; set; } = "PDE PLANEACION";
    public string Observation { get; set; } = "";
    public string Client { get; set; } = "";
    public string Reference { get; set; } = "";
    public string Executive { get; set; } = "";
    public string SourcesJson { get; set; } = "{}";
    public string ManualValuesJson { get; set; } = "{}";
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class TraficoBatch
{
    public Guid Id { get; set; }
    public Guid OwnerUserId { get; set; }
    public string Kind { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string FileName { get; set; } = "";
    public byte[] OriginalBytes { get; set; } = [];
    public string RowsJson { get; set; } = "[]";
    public string PreviewJson { get; set; } = "[]";
    public string State { get; set; } = "Preview";
    public int Version { get; set; } = 1;
    public int IgnoredRows { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }
}

public sealed class TraficoTrackingEvent
{
    public Guid Id { get; set; }
    public Guid EntryId { get; set; }
    public Guid ActorUserId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateOnly IngressDate { get; set; }
    public string Status { get; set; } = "";
    public string Observation { get; set; } = "";
    public int Version { get; set; }
    public string ValuesJson { get; set; } = "{}";
}
