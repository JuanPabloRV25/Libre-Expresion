using Portal.Application.Commercial.Reports;

namespace Portal.UnitTests;

public sealed class ReportRemissionPolicyTests
{
    private static AddRemissionRequest Request => new(1, "7100", "R01", "901", "2026-10-16",
        "Cliente ficticio", "CONTADO", 25.50m, "Remisión ficticia", "PRODUCTO A", "Comercial ficticio");

    public static IEnumerable<object[]> MissingFields()
    {
        yield return [Request with { Op = null }];
        yield return [Request with { Factura = " " }];
        yield return [Request with { Number = "" }];
        yield return [Request with { Date = null }];
        yield return [Request with { Client = " " }];
        yield return [Request with { Term = null }];
        yield return [Request with { Amount = null }];
        yield return [Request with { Detail = "\n\t" }];
        yield return [Request with { Line = null }];
        yield return [Request with { Seller = "" }];
    }

    [Theory, MemberData(nameof(MissingFields))]
    public void All_ten_fields_are_required(AddRemissionRequest request) =>
        Assert.Throws<ReportValidationException>(() => ReportRemissionPolicy.Create(request, "remission:test"));

    [Theory]
    [InlineData("2026-02-30")]
    [InlineData("16/10/2026")]
    public void Date_must_be_real_and_use_the_contract_format(string date) =>
        Assert.Throws<ReportValidationException>(() => ReportRemissionPolicy.Create(Request with { Date = date }, "remission:test"));

    [Fact]
    public void Money_and_excel_limits_are_enforced()
    {
        Assert.Throws<ReportValidationException>(() => ReportRemissionPolicy.Create(Request with { Amount = 1.001m }, "r"));
        Assert.Throws<ReportValidationException>(() => ReportRemissionPolicy.Create(Request with { Amount = 1000000000000m }, "r"));
        Assert.Throws<ReportValidationException>(() => ReportRemissionPolicy.Create(Request with { Detail = new string('a', 32768) }, "r"));
        Assert.Throws<ReportValidationException>(() => ReportRemissionPolicy.Create(Request with { Seller = "Nombre\u0001" }, "r"));
        Assert.Equal(0m, ReportRemissionPolicy.Create(Request with { Amount = 0m }, "r").Amount);
    }

    [Fact]
    public void Manual_amount_survives_single_or_multiple_OP_edits_without_imported_amount_inference()
    {
        var row = ReportRemissionPolicy.Create(Request, "remission:test");
        var data = new SalesReportData { Preparation = new() { RuleVersion = 4, Rows = [row], AutomaticRows = [row], Review = new() } };
        var changed = ReportPreparationEngine.Apply(data, [new() { Key = row.Key, Op = "7100/7101", SetAmount = true, Amount = 45m }], "auxiliar");
        Assert.Equal(45m, Assert.Single(changed.Rows).Amount);
        changed = ReportPreparationEngine.Apply(data, [new() { Key = row.Key, Op = "7102", SetAmount = true, Amount = 65m }], "auxiliar");
        Assert.Equal(65m, Assert.Single(changed.Rows).Amount);
        Assert.Equal("remission", Assert.Single(changed.Rows).AmountMode);
        Assert.Throws<ReportValidationException>(() => ReportPreparationEngine.Apply(data, [new() { Key = row.Key, Factura = "" }], "auxiliar"));
        Assert.Equal(65m, Assert.Single(data.Preparation.Rows).Amount);
    }

    [Fact]
    public void A_complete_remission_is_human_and_ready_for_exact_version_approval_without_automatic_source_findings()
    {
        var row = ReportRemissionPolicy.Create(Request, "remission:test");
        var data = new SalesReportData { Preparation = new() { RuleVersion = 4, Rows = [row], AutomaticRows = [row], Review = new() } };
        ReportReviewPolicy.Reconcile(data);
        var summary = ReportReviewPolicy.Summary(data);
        Assert.Equal(0, summary.PendingCases);
        Assert.Equal(1, summary.HumanResolvedRows);
        Assert.Equal(0, summary.AutomaticRows);
        ReportReviewPolicy.Approve(data.Preparation, "auxiliar", 2, DateTimeOffset.UtcNow);
        Assert.True(ReportReviewPolicy.IsApproved(data.Preparation, 2));

        var previous = data.Preparation;
        ReportPreparationEngine.Apply(data, [new() { Key = row.Key, Client = "Cliente corregido" }], "auxiliar");
        ReportReviewPolicy.Reconcile(data, previous);
        Assert.False(ReportReviewPolicy.IsApproved(data.Preparation));
        previous = data.Preparation;
        ReportPreparationEngine.Apply(data, [new() { Key = row.Key, Restore = true }], "auxiliar");
        ReportReviewPolicy.Reconcile(data, previous);
        Assert.Equal(row.Client, Assert.Single(data.Preparation.Rows).Client);
        Assert.Equal(0, ReportReviewPolicy.Summary(data).PendingCases);
        Assert.False(ReportReviewPolicy.IsApproved(data.Preparation));
    }

    [Fact]
    public void Replacing_legacy_source_preserves_manual_rows_outside_matching_and_replacement_counts()
    {
        var manual = ReportRemissionPolicy.Create(Request, "remission:test");
        var original = new SalesReportData { Remissions = [manual], Details = [new() { Id = "old", MatchKey = "same" }] };
        var incoming = new SalesReportData { Details = [new() { Id = "new", MatchKey = "same" }] };
        SalesReportEngine.ReplaceSource(original, incoming, out var retained, out var added, out var removed);
        Assert.Equal((1, 0, 0), (retained, added, removed));
        Assert.Equal(manual, Assert.Single(SalesReportEngine.Groups(incoming), row => row.IsRemission));
        Assert.Equal(2, SalesReportEngine.Groups(incoming).Length);
        Assert.Single(incoming.Details);
    }
}
