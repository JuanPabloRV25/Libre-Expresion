using Portal.Application.Commercial.QuotationDashboard;

namespace Portal.UnitTests;

public sealed class QuotationDashboardTests
{
    private static QuotationSourceRow Row(string id, string state = "Pendiente", string product = "Caja ficticia", decimal? approved = null)
    {
        var cells = Enumerable.Repeat("", 36).ToArray();
        cells[0] = id; cells[3] = "2026-10-01"; cells[4] = "2026-10-02"; cells[6] = state;
        cells[10] = "Empresa ficticia"; cells[11] = "Asesor ficticio"; cells[12] = product; cells[34] = "Pendiente";
        return new("Worksheet", 3, cells, new(2026, 10, 1), new(2026, 10, 2), null,
            [new(10, 2, 20), new(20, 1.5m, 30), new(null, 0, 0), new(null, null, null), new(null, null, null)], approved);
    }
    private static QuotationDashboardRead Read(params QuotationSourceRow[] rows) => QuotationDashboardEngine.Calculate("2026-10", "test",
        new(Guid.NewGuid(), "ficticio.xlsx", "hash", DateTimeOffset.UtcNow, 1), rows, new(2026, 10, 3, 4, 59, 0, TimeSpan.Zero));

    [Fact]
    public void Full_identifiers_and_product_lines_are_counted_once_without_summing_price_alternatives()
    {
        var result = Read(Row("0001-1"), Row("0001-1", product: "Bolsa ficticia"), Row("0001-2", "Convertida en OP (Indirecta)"));
        Assert.Equal(2, result.Metrics!.Quotations); Assert.Equal(3, result.Metrics.SourceRows);
        Assert.Equal(0.5m, result.Metrics.Conversion); Assert.Equal(1, result.Metrics.Converted);
        Assert.Equal(60, result.Options[0].Total); Assert.Equal(90, result.Options[1].Total);
        Assert.Null(result.Options[2].Total); Assert.Equal(0, result.Options[2].Rows);
        Assert.Null(result.Metrics.ApprovedValue); Assert.Equal(1, result.Metrics.MissingApprovedValues);
        Assert.Equal(2, result.Products.Single(p => p.Name == "Caja ficticia").Count);
        Assert.Equal(2, result.Daily.Single().Count);
        Assert.Equal(2, QuotationDashboardEngine.Records([Row("0001-1"), Row("0001-2")]).Length);
    }
    [Fact]
    public void Approved_value_is_retained_once_and_zero_is_distinct_from_missing()
    {
        var result = Read(Row("A", "Convertida en OP", approved: 45), Row("A", "Convertida en OP", approved: 45), Row("B", "Aprobada", approved: 0));
        Assert.Equal(45, result.Metrics!.ApprovedValue); Assert.Equal(0, result.Metrics.MissingApprovedValues);
        Assert.Null(Read(Row("A", "Convertida en OP", approved: 45), Row("A", "Convertida en OP")).Metrics!.ApprovedValue);
    }
    [Fact]
    public void Conflicts_and_unknown_states_block_conversion_instead_of_inventing_a_percentage()
    {
        var result = Read(Row("A"), Row("A", "Rechazada"), Row("B", "Estado nuevo"));
        Assert.Equal(1, result.Metrics!.Conflicting); Assert.Equal(1, result.Metrics.Other); Assert.Null(result.Metrics.Conversion);
        Assert.Equal(0, result.Metrics.Converted);
    }
    [Fact]
    public void Expiry_uses_today_in_Bogota_and_only_followup_states()
    {
        Assert.Equal(0, Read(Row("A")).Metrics!.Overdue); // 04:59 UTC is still Oct 2 in Bogotá.
        var result = QuotationDashboardEngine.Calculate("2026-10", "test", new(Guid.NewGuid(), "f.xlsx", "h", DateTimeOffset.UtcNow, 1),
            [Row("A"), Row("B", "Pendiente (CT no enviada)"), Row("C", "Rechazada"), Row("D", "Convertida en OP")],
            new(2026, 10, 3, 5, 0, 0, TimeSpan.Zero));
        Assert.Equal(2, result.Metrics!.Overdue);
    }
    [Fact]
    public void Empty_source_is_unknown_and_details_use_the_same_breakdown_membership()
    {
        Assert.Null(QuotationDashboardEngine.Calculate("2026-10", "empty", null, [], DateTimeOffset.UtcNow).Metrics);
        var record = QuotationDashboardEngine.Records([Row("001-2")]).Single();
        Assert.True(QuotationDashboardEngine.Matches(record, new("2026-10", "test", Dimension: "product", Value: "Caja ficticia", Search: "001-2")));
        Assert.False(QuotationDashboardEngine.Matches(record, new("2026-10", "test", Dimension: "status", Value: "Convertida en OP")));
    }

    [Fact]
    public void Day_and_option_drilldowns_match_distinct_quotations_including_zero_quantity()
    {
        var row = Row("0001-1");
        var second = Row("0001-2") with { Registered = new(2026, 10, 2), Options = [new(0, 2, 0), new(null, null, null), new(null, null, null), new(null, null, null), new(null, null, null)] };
        var records = QuotationDashboardEngine.Records([row, row, second]);
        Assert.Single(records, r => QuotationDashboardEngine.Matches(r, new("2026-10", "test", Dimension: "registered", Value: "2026-10-01")));
        Assert.DoesNotContain(records, r => QuotationDashboardEngine.Matches(r, new("2026-10", "test", Dimension: "registered", Value: "2026-10-03")));
        Assert.Equal(2, records.Count(r => QuotationDashboardEngine.Matches(r, new("2026-10", "test", Dimension: "option", Value: "1"))));
        Assert.Single(records, r => QuotationDashboardEngine.Matches(r, new("2026-10", "test", Dimension: "option", Value: "2")));
        Assert.DoesNotContain(records, r => QuotationDashboardEngine.Matches(r, new("2026-10", "test", Dimension: "option", Value: "5")));
    }
}
