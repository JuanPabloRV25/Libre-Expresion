using Portal.Application.Commercial.SalesDashboard;

namespace Portal.UnitTests;

public sealed class DashboardCancellationTests
{
    [Theory]
    [InlineData("FE01", "321 ANULADA", "Cliente ficticio")]
    [InlineData("FE01", "321", "ANULADA")]
    [InlineData("FE01", "321", "Informa la responsable que se anuló la FE01 321 por una prueba")]
    public void Recognizes_explicit_source_evidence_for_the_same_empty_invoice(string type, string number, string client)
        => Assert.NotNull(DashboardCancellation.Evidence(type, number, client, [], null));

    [Fact]
    public void Recognizes_a_literal_cancelled_detail_without_treating_missing_data_as_zero()
    {
        Assert.NotNull(DashboardCancellation.Evidence("FE01", "321", "Cliente ficticio", [" ANULADA "], 0));
        Assert.Null(DashboardCancellation.Evidence("FE01", "321", "Cliente ficticio", [], null));
    }

    [Theory]
    [InlineData("Informa que NO se anuló la FE01 321")]
    [InlineData("Informa que se anuló la FE01 3210")]
    [InlineData("Informa que se anuló la NC01 321")]
    [InlineData("Productos Anulados SAS")]
    public void Does_not_infer_cancellation_from_negation_another_invoice_or_a_customer_name(string client)
        => Assert.Null(DashboardCancellation.Evidence("FE01", "321", client, [], null));

    [Fact]
    public void Does_not_silently_remove_a_nonzero_amount()
        => Assert.Null(DashboardCancellation.Evidence("FE01", "321 ANULADA", "ANULADA", [], 100));
}
