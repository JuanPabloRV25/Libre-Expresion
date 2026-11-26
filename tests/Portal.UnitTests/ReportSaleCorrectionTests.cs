using System.Text.Json;
using Portal.Application.Commercial.Reports;

namespace Portal.UnitTests;

public sealed class ReportSaleCorrectionTests
{
    private static readonly DateTimeOffset When = DateTimeOffset.Parse("2026-10-27T17:00:00Z");
    private static OpRecordDto History(string number)
    {
        var cells = Enumerable.Repeat("", 21).ToArray(); cells[0] = number; cells[5] = "Cliente ficticio"; cells[6] = "Referencia ficticia";
        return new(Guid.NewGuid(), number, "", cells[5], "Producto ficticio", null, When, "Histórico", new() { Cells = cells });
    }
    private static SalesReportData Data(bool splitSource = true)
    {
        var details = Enumerable.Range(1, splitSource ? 2 : 1).Select(i => new SalesDetail
        {
            Id = i.ToString(), Number = "FICT-1", ManagerOp = "7000", RawAmount = 4800000m,
            Detail = "Producto ficticio / venta " + i, Line = "Empaque", Client = "Cliente ficticio",
            Date = "2026-10-27", SourceRow = i + 1, SourceFile = "ficticio.xlsx", Sheet = "Ventas", Seller = "Ficticio"
        }).ToList();
        var data = new SalesReportData { Details = details };
        ReportPreparationEngine.Prepare(data, [History("7000"), History("7001")]);
        return data;
    }
    private static SaleCorrectionCommand Command(SalesReportData data, bool split = true) => new(data.Preparation!.Rows[0].Key,
        split ? [new(["1"], data.Preparation.History[0].Id, 3000000m), new(["2"], data.Preparation.History[1].Id, 1800000m)]
            : [new(data.Preparation.Rows[0].DetailIds, data.Preparation.History[1].Id, 0m)],
        "Manager repite la OP y el total; se verifica cada venta.");

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData(" \t\r\n", "")]
    [InlineData("OK", "OK")]
    [InlineData("  Motivo verificado.  ", "Motivo verificado.")]
    public void Optional_reason_preserves_the_correction_audit_and_originals(string? reason, string expected)
    {
        var data = Data(); var before = JsonSerializer.Serialize(data.Details);
        ReportSaleCorrectionPolicy.Apply(data, [Command(data) with { Reason = reason }], "auxiliar", 2, When);
        Assert.Equal(before, JsonSerializer.Serialize(data.Details));
        Assert.Equal(new[] { 3000000m, 1800000m }, data.Preparation!.Rows.Select(r => r.Amount!.Value));
        Assert.All(data.Preparation.Changes.Where(c => c.Kind == "sale_separated"), c =>
        { Assert.Equal(expected, c.Reason); Assert.Equal("auxiliar", c.Actor); Assert.Equal(2, c.ReportVersion); Assert.Equal(When, c.OccurredAt); });
    }

    [Theory]
    [InlineData(1000, true)]
    [InlineData(1001, false)]
    [InlineData(0, false)]
    public void Optional_reason_retains_size_and_control_character_limits(int length, bool allowed)
    {
        var data = Data(); var command = Command(data) with { Reason = length == 0 ? "motivo\0inválido" : new string('x', length) };
        if (allowed) ReportSaleCorrectionPolicy.Apply(data, [command], "auxiliar", 2, When);
        else
        {
            var before = JsonSerializer.Serialize(data);
            Assert.Throws<ReportValidationException>(() => ReportSaleCorrectionPolicy.Apply(data, [command], "auxiliar", 2, When));
            Assert.Equal(before, JsonSerializer.Serialize(data));
        }
    }

    [Fact]
    public void Splitting_repeated_Manager_rows_preserves_originals_and_resolves_only_the_real_sales()
    {
        var data = Data(); var source = JsonSerializer.Serialize(data.Details); var baseline = data.Preparation!.AutomaticRows[0];
        var command = Command(data);
        ReportSaleCorrectionPolicy.Apply(data, [command], "auxiliar", 2, When);
        var prepared = data.Preparation!;
        Assert.Equal(2, prepared.Rows.Count);
        Assert.Equal(new[] { "7000", "7001" }, prepared.Rows.Select(r => r.Op));
        Assert.Equal(new[] { 3000000m, 1800000m }, prepared.Rows.Select(r => r.Amount!.Value));
        Assert.Equal(4800000m, prepared.Rows.Sum(r => r.Amount));
        Assert.All(prepared.Rows, r => { Assert.True(r.SaleCorrection); Assert.Equal("corrected", r.AmountMode); Assert.Single(r.DetailIds); Assert.Single(r.Details); });
        Assert.Equal(source, JsonSerializer.Serialize(data.Details));
        Assert.Equal(JsonSerializer.Serialize(baseline), JsonSerializer.Serialize(prepared.AutomaticRows.Single(r => r.Key == baseline.Key)));
        Assert.Single(prepared.Review!.ArchivedCases!);
        Assert.Equal(0, prepared.Review.Summary.PendingCases);
        Assert.Equal(2, prepared.Review.Summary.HumanResolvedRows);
        Assert.Equal(2, prepared.Changes.Count(c => c.Kind == "sale_separated" && c.Manual && c.Actor == "auxiliar" && c.ReportVersion == 2));
        Assert.All(prepared.Review.Decisions.Where(d => d.Action == "correct_sale"), d => Assert.Equal(When, d.OccurredAt));
        ReportReviewPolicy.Approve(prepared, "auxiliar", 2, When);
        Assert.True(ReportReviewPolicy.IsApproved(prepared, 2));
        Assert.False(ReportPreparationEngine.IncompleteTotals(prepared));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Explicit_single_sale_correction_allows_zero_and_survives_serialization_and_unrelated_edits(bool repeated)
    {
        var data = Data(repeated);
        ReportSaleCorrectionPolicy.Apply(data, [Command(data, false)], "auxiliar", 2, When);
        data = JsonSerializer.Deserialize<SalesReportData>(JsonSerializer.Serialize(data))!;
        var row = Assert.Single(data.Preparation!.Rows);
        var previous = JsonSerializer.Deserialize<PreparedReportData>(JsonSerializer.Serialize(data.Preparation))!;
        ReportPreparationEngine.Apply(data, [new() { Key = row.Key, Factura = "F02" }], "auxiliar");
        ReportReviewPolicy.Reconcile(data, previous, "auxiliar", 3, When);
        row = Assert.Single(data.Preparation.Rows);
        Assert.Equal(0m, row.Amount); Assert.Equal("corrected", row.AmountMode); Assert.Equal("7001", row.Op);
        Assert.Equal(0, data.Preparation.Review!.Summary.PendingCases);
        Assert.All(data.Details, d => Assert.Equal(4800000m, d.RawAmount));
        Assert.Throws<ReportValidationException>(() => ReportPreparationEngine.Apply(data, [new() { Key = row.Key, Restore = true }], "auxiliar"));
    }

    [Theory]
    [InlineData("missing-source")]
    [InlineData("duplicate-source")]
    [InlineData("foreign-source")]
    [InlineData("foreign-op")]
    [InlineData("same-op")]
    [InlineData("missing-amount")]
    [InlineData("precision")]
    [InlineData("overflow")]
    [InlineData("reason")]
    [InlineData("foreign-row")]
    public void Invalid_corrections_are_atomic(string scenario)
    {
        var data = Data(); var valid = Command(data); var parts = valid.Parts.ToList();
        switch (scenario)
        {
            case "missing-source": parts.RemoveAt(1); break;
            case "duplicate-source": parts[1] = parts[1] with { DetailIds = ["1"] }; break;
            case "foreign-source": parts[1] = parts[1] with { DetailIds = ["foreign"] }; break;
            case "foreign-op": parts[1] = parts[1] with { HistoryId = Guid.NewGuid() }; break;
            case "same-op": parts[1] = parts[1] with { HistoryId = parts[0].HistoryId }; break;
            case "missing-amount": parts[1] = parts[1] with { Amount = null }; break;
            case "precision": parts[1] = parts[1] with { Amount = 1.001m }; break;
            case "overflow": parts[1] = parts[1] with { Amount = decimal.MinValue }; break;
        }
        var command = valid with { Parts = parts, Reason = scenario == "reason" ? new string('x', 1001) : valid.Reason, Key = scenario == "foreign-row" ? "foreign" : valid.Key };
        var before = JsonSerializer.Serialize(data);
        Assert.Throws<ReportValidationException>(() => ReportSaleCorrectionPolicy.Apply(data, [command], "auxiliar", 2, When));
        Assert.Equal(before, JsonSerializer.Serialize(data));
    }

    [Fact]
    public void Other_findings_and_file_incidents_are_not_confirmed_by_an_OP_amount_correction()
    {
        var data = Data(false);
        data.Details[0].Line = "";
        data.Warnings.Add("Advertencia ficticia de archivo");
        ReportPreparationEngine.Prepare(data, data.Preparation!.History);
        ReportSaleCorrectionPolicy.Apply(data, [Command(data, false)], "auxiliar", 2, When);
        Assert.Equal(2, data.Preparation!.Review!.Summary.PendingCases);
        Assert.Throws<ReportValidationException>(() => ReportReviewPolicy.Approve(data.Preparation, "auxiliar", 2, When));
    }

    [Fact]
    public void Splitting_keeps_existing_manual_metadata_and_refuses_to_lose_an_edited_combined_detail()
    {
        var data = Data(); var key = data.Preparation!.Rows[0].Key;
        ReportPreparationEngine.Apply(data, [new() { Key = key, Client = "Cliente corregido ficticio", Factura = "F99" }], "auxiliar");
        ReportSaleCorrectionPolicy.Apply(data, [Command(data)], "auxiliar", 2, When);
        Assert.All(data.Preparation!.Rows, r => { Assert.Equal("Cliente corregido ficticio", r.Client); Assert.Equal("F99", r.Factura); });
        data = Data(); key = data.Preparation!.Rows[0].Key;
        ReportPreparationEngine.Apply(data, [new() { Key = key, Detail = "Texto reunido corregido que no se puede repartir" }], "auxiliar");
        var before = JsonSerializer.Serialize(data);
        Assert.Throws<ReportValidationException>(() => ReportSaleCorrectionPolicy.Apply(data, [Command(data)], "auxiliar", 2, When));
        Assert.Equal(before, JsonSerializer.Serialize(data));
    }

    [Fact]
    public void Revising_a_correction_invalidates_approval_and_does_not_rejoin_separated_sales()
    {
        var data = Data(); ReportSaleCorrectionPolicy.Apply(data, [Command(data)], "auxiliar", 2, When);
        ReportReviewPolicy.Approve(data.Preparation!, "auxiliar", 2, When);
        var row = data.Preparation!.Rows[0];
        ReportSaleCorrectionPolicy.Apply(data, [new(row.Key, [new(row.DetailIds, data.Preparation.History[0].Id, 2500000m)], "Corrección verificada nuevamente.")], "auxiliar", 3, When);
        Assert.False(ReportReviewPolicy.IsApproved(data.Preparation, 2));
        Assert.Equal(2, data.Preparation.Rows.Count);
        Assert.Equal(2500000m, data.Preparation.Rows[0].Amount);
        Assert.Equal(1800000m, data.Preparation.Rows[1].Amount);
    }
}
