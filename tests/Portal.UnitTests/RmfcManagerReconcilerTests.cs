using System.Text.Json;
using Portal.Application.Commercial.Rmfc;

namespace Portal.UnitTests;

public sealed class RmfcManagerReconcilerTests
{
    private static readonly DateOnly Day = new(2026, 11, 11);
    private static RmfcSourceRow Part(int excelRow, string type, string number, decimal quantity, decimal amount) => new()
    {
        Id = Guid.NewGuid(), ExcelRow = excelRow, McnFecha = Day, McnTipoDoc = type, McnNumeDoc = number,
        McnCantid = quantity, McnParciO = amount, McnVincula = type == "RM01" ? "900123456" : "",
        VinNombre = type == "RM01" ? "Cliente ficticio" : "", McnProduct = type == "RM01" ? "P001" : "",
        ProNombre = type == "RM01" ? "Producto ficticio" : ""
    };
    private static RmfcReportData Data(params RmfcSourceRow[] rows)
    {
        var data = new RmfcReportData { SourceRows = [.. rows], OriginalRows = [.. rows], History =
            [new() { Id = Guid.NewGuid(), Op = "4500", Client = "Nombre histórico distinto", Nit = "900.123.456-7",
                Reference = "Otra descripción histórica", ProductCode = "P001" }] };
        data.Preparation = RmfcEngine.Prepare(data.SourceRows, data.History, data.Decisions); return data;
    }
    private static RmfcManagerLink Link(string invoice = "900", string op = "4500") =>
        new(Guid.NewGuid(), "Manager ficticio.xlsx", new string('a', 64), "Hoja1", 2, Day, "Cliente ficticio", invoice, "005", op);
    private static RmfcRow Main(RmfcReportData data) => Assert.Single(RmfcDocuments.Project(data.Preparation!, data.Decisions).Rows);

    [Fact]
    public void Explicit_sales_link_works_without_adjacency_and_preserves_parts_amounts_and_uncertain_quantity()
    {
        var data = Data(Part(8, "FE01", "900", 20, 0), Part(2, "RM01", "005", 10, 2.25m),
            Part(30, "FE01", "900", 10, 0), Part(19, "RM01", "005", 20, 3.50m));
        var original = JsonSerializer.Serialize(data.SourceRows); var before = Main(data);
        var plan = RmfcManagerReconciler.Build(data, [Link()]);
        Assert.Single(plan.Documents); Assert.Single(plan.Ops); Assert.Empty(plan.UnresolvedOps);
        Assert.True(RmfcManagerReconciler.Apply(data, plan)); var row = Main(data);
        Assert.Equal("4500", row.Op); Assert.Equal("900", row.Documents[1].DocumentNumber);
        Assert.Equal("FE01", row.Documents[1].DocumentType); Assert.Equal(5.75m, row.Partial); Assert.Null(row.Quantity);
        Assert.Equal(before.SourceRowIds, row.SourceRowIds); Assert.Equal(before.Id, row.Id);
        Assert.Equal(original, JsonSerializer.Serialize(data.SourceRows));
        Assert.False(RmfcManagerReconciler.Apply(data, RmfcManagerReconciler.Build(data, [Link()])));
    }

    [Theory]
    [InlineData("900", 3)]
    [InlineData("901", 2)]
    public void Missing_invoice_or_inconsistent_quantities_never_creates_a_relationship(string invoice, int quantity)
    {
        var data = Data(Part(2, "RM01", "005", 2, 100), Part(3, "FE01", invoice, quantity, 0));
        var plan = RmfcManagerReconciler.Build(data, [Link()]);
        Assert.Empty(plan.Documents); Assert.Empty(plan.Ops); Assert.False(RmfcManagerReconciler.Apply(data, plan));
    }

    [Theory]
    [InlineData("other-client")]
    [InlineData("other-sku")]
    [InlineData("blank-op")]
    [InlineData("two-ops")]
    public void Documentary_link_does_not_hide_missing_or_contradictory_OP_evidence(string conflict)
    {
        var data = Data(Part(2, "RM01", "005", 2, 100), Part(3, "FE01", "900", 2, 0));
        if (conflict == "other-client") data.History[0] = data.History[0] with { Nit = "999999999" };
        if (conflict == "other-sku") data.History[0] = data.History[0] with { ProductCode = "P002" };
        RmfcManagerLink[] links = conflict == "two-ops" ? [Link(), Link(op: "4501")] : [Link(op: conflict == "blank-op" ? "" : "4500")];
        var plan = RmfcManagerReconciler.Build(data, links);
        Assert.Single(plan.Documents); Assert.Empty(plan.Ops); Assert.Single(plan.UnresolvedOps);
        Assert.True(RmfcManagerReconciler.Apply(data, plan)); var row = Main(data);
        Assert.Equal("", row.Op); Assert.Contains(row.Findings, f => f.Field == "op" && f.Code == "reference_review");
        Assert.Equal("900", row.Documents[1].DocumentNumber);
        Assert.False(RmfcManagerReconciler.Apply(data, RmfcManagerReconciler.Build(data, links)));
    }

    [Fact]
    public void Conflicting_invoices_and_different_dates_or_clients_do_not_link()
    {
        var data = Data(Part(2, "RM01", "005", 2, 100), Part(3, "FE01", "900", 2, 0));
        Assert.Empty(RmfcManagerReconciler.Build(data, [Link(), Link("901")]).Documents);
        Assert.Empty(RmfcManagerReconciler.Build(data, [Link() with { Date = Day.AddDays(1) }]).Documents);
        Assert.Empty(RmfcManagerReconciler.Build(data, [Link() with { Client = "Otro cliente" }]).Documents);
        Assert.Empty(RmfcManagerReconciler.Build(data, [Link() with { Remission = "000005" }]).Documents);
    }

    [Fact]
    public void Explicit_empty_human_OP_and_document_decisions_are_preserved()
    {
        var data = Data(Part(2, "RM01", "005", 2, 100), Part(3, "FE01", "900", 2, 0)); var row = Main(data);
        data.Decisions.Documents.Add(new(row.Id, null, "", ""));
        data.Decisions.Rows.Add(new(row.Id, row.SourceRowIds, ["op"], row with { Op = "" }));
        data.Preparation = RmfcEngine.Prepare(data.SourceRows, data.History, data.Decisions);
        var plan = RmfcManagerReconciler.Build(data, [Link()]);
        Assert.Empty(plan.Documents); Assert.Empty(plan.Ops); Assert.False(RmfcManagerReconciler.Apply(data, plan));
    }

    [Fact]
    public void Unrelated_sales_source_does_not_revise_an_existing_review()
    {
        var data = Data(Part(2, "RM01", "005", 2, 100), Part(3, "FE01", "900", 2, 0));
        var relevant = Link(op: ""); var unrelated = Link() with { Date = Day.AddDays(1), Sha256 = new string('b', 64) };
        Assert.True(RmfcManagerReconciler.Apply(data, RmfcManagerReconciler.Build(data, [relevant])));
        Assert.False(RmfcManagerReconciler.Apply(data, RmfcManagerReconciler.Build(data, [relevant, unrelated])));
    }

    [Fact]
    public void Existing_document_conflict_blocks_OP_and_preserves_the_existing_document()
    {
        var data = Data(Part(2, "RM01", "005", 2, 100), Part(3, "FE01", "900", 2, 0)); var row = Main(data);
        data.Decisions.Documents.Add(new(row.Id, null, "FE03", "777"));
        var plan = RmfcManagerReconciler.Build(data, [Link()]);
        Assert.Empty(plan.Documents); Assert.Empty(plan.Ops); Assert.Single(plan.UnresolvedOps);
        RmfcManagerReconciler.Apply(data, plan); Assert.Equal("777", Main(data).Documents[1].DocumentNumber);
    }
}
