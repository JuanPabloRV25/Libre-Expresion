namespace Portal.Domain.Financial.Cartera;

public sealed class CarteraCommunication
{
    public Guid Id { get; init; }
    public Guid CutId { get; init; }
    public Guid ActorId { get; init; }
    public string Target { get; init; } = "";
    public string? CustomerNit { get; init; }
    public Guid? AdvisorId { get; init; }
    public string To { get; init; } = "";
    public string? AdditionalToJson { get; init; }
    public string? Copy { get; init; }
    public string Subject { get; init; } = "";
    public string Body { get; init; } = "";
    public string AttachmentsJson { get; init; } = "";
    public string Status { get; set; } = "";
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class CarteraTracking
{
    public Guid Id { get; init; }
    public string DocumentKey { get; init; } = "";
    public Guid PreviousId { get; init; }
    public Guid CutId { get; init; }
    public int RowId { get; init; }
    public Guid ActorId { get; init; }
    public string Status { get; init; } = "";
    public string? Note { get; init; }
    public DateTimeOffset RecordedAt { get; init; }
}
