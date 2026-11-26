namespace Portal.Domain.Financial.Cartera;

public static class CarteraPermissions
{
    public const string View = "financial.cartera.view";
    public const string Import = "financial.cartera.import";
    public const string Export = "financial.cartera.export";
    public const string Advisors = "financial.cartera.advisors";
    public const string Communications = "financial.cartera.communications";
    public const string Collections = "financial.cartera.collections";
    public static readonly string[] All = [View, Import, Export, Advisors, Communications, Collections];
}

public sealed class CarteraCut
{
    public Guid Id { get; init; }
    public DateOnly CutDate { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public Guid CreatedBy { get; init; }
    public string SourceName { get; init; } = "";
    public string SourceHash { get; init; } = "";
    public string ResultHash { get; init; } = "";
    public byte[] Source { get; init; } = [];
    public string RowsJson { get; init; } = "";
}

public sealed class CarteraAdvisor
{
    public Guid Id { get; init; }
    public string Name { get; set; } = "";
    public string NameKey { get; set; } = "";
    public string? ManagerCode { get; set; }
    public bool IsActive { get; set; }
    public Guid Version { get; set; }
}
