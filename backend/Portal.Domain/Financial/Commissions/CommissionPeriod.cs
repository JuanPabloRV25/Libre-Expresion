namespace Portal.Domain.Financial.Commissions;

public static class CommissionPermissions
{
    public const string View = "financial.commissions.view";
    public const string Prepare = "financial.commissions.prepare";
    public const string Rules = "financial.commissions.rules";
    public const string Approve = "financial.commissions.approve";
    public const string Export = "financial.commissions.export";
    public static readonly string[] All = [View, Prepare, Rules, Approve, Export];
}

public sealed class CommissionPeriod
{
    public DateOnly Month { get; init; }
    public Guid Version { get; set; }
    public string Status { get; set; } = "Borrador";
    public string Data { get; set; } = "{}";
}

public sealed class CommissionSource
{
    public Guid Id { get; init; }
    public DateOnly Month { get; init; }
    public string Name { get; init; } = "";
    public string Hash { get; init; } = "";
    public byte[] Content { get; init; } = [];
    public DateTimeOffset CreatedAt { get; init; }
    public Guid CreatedBy { get; init; }
}

public sealed class CommissionSettlement
{
    public string InvoiceKey { get; init; } = "";
    public DateOnly Month { get; init; }
}

public sealed class CommissionDelivery
{
    public Guid Id { get; init; }
    public DateOnly Month { get; init; }
    public Guid RecipientId { get; init; }
    public Guid SenderId { get; init; }
    public string Advisor { get; init; } = "";
    public DateTimeOffset SentAt { get; init; }
    public DateTimeOffset? ReadAt { get; set; }
}
