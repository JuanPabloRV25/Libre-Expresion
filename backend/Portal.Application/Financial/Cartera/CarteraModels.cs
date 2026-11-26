namespace Portal.Application.Financial.Cartera;

public sealed record CarteraRow(
    int Id, string Sheet, int SourceRow, string Company, string DocumentClass, string DocumentType,
    string Number, string Installment, string Nit, string Client, int Term, DateOnly Start, DateOnly Due,
    int Age, string ManagerCode, decimal SourceBalance, decimal?[] Bands,
    Guid? AdvisorId = null, string? Advisor = null, bool AdvisorPending = false,
    string? AdjustmentReason = null)
{
    public decimal Overdue => Bands.Skip(2).Sum(x => x ?? 0);
    public decimal Total => Bands.Sum(x => x ?? 0);
    public decimal OverdueShare => Total == 0 ? 0 : Overdue / Total;
    public bool BandPending => Bands[5] is not (null or 0) && Age > 120;
}

public sealed record CarteraTotal(decimal[] Bands, decimal Overdue, decimal Total, int Count)
{
    public static CarteraTotal From(IEnumerable<CarteraRow> rows)
    {
        var bands = new decimal[7];
        var count = 0;
        foreach (var row in rows)
        {
            count++;
            for (var i = 0; i < bands.Length; i++)
                bands[i] += row.Bands[i] ?? 0;
        }
        return new(bands, bands.Skip(2).Sum(), bands.Sum(), count);
    }
}

public sealed record CarteraAdjustment(int RowId, Guid AdvisorId, string Reason);
public sealed record CarteraAdvisorUpdate(string Name, string? ManagerCode, bool IsActive, Guid? Version);
public sealed record CarteraCutInfo(Guid Id, DateOnly CutDate, DateTimeOffset CreatedAt, string SourceName);
public sealed record CarteraPreview(DateOnly CutDate, string Fingerprint, CarteraRow[] Rows);
public sealed record CarteraCutReport(CarteraCutInfo Cut, CarteraRow[] Rows);

public static class CarteraReports
{
    public const int MinimumAdvisorAge = 30;
    public static IEnumerable<CarteraRow> ForAdvisor(IEnumerable<CarteraRow> rows, Guid advisorId) =>
        rows.Where(row => row.AdvisorId == advisorId && row.Age >= MinimumAdvisorAge);

    public static IEnumerable<CarteraRow> ForClient(IEnumerable<CarteraRow> rows, string nit) =>
        rows.Where(row => row.Nit == nit);
}
