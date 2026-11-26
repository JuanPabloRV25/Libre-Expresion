using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.IntegrationTests;

public sealed class FinalCommercialWorkbookTests
{
    [Fact]
    public void Primary_sales_sheet_wins_over_an_auxiliary_tab_even_when_its_header_uses_an_alias()
    {
        using var workbook = new XSSFWorkbook();
        void Sheet(string name, string opHeader, double amount)
        {
            var sheet = workbook.CreateSheet(name); var header = sheet.CreateRow(2);
            for (var c = 0; c < ReportExcel.OutputHeaders.Length; c++) header.CreateCell(c + 1).SetCellValue(ReportExcel.OutputHeaders[c]);
            header.GetCell(1).SetCellValue(opHeader);
            var row = sheet.CreateRow(3); string[] values = ["123", "FE01", "900", "2026-10-08", "Cliente de prueba", "30", "", "Referencia", "Línea de prueba", "Asesora de prueba"];
            for (var c = 0; c < values.Length; c++) row.CreateCell(c + 1).SetCellValue(values[c]);
            row.GetCell(7).SetCellValue(amount);
        }
        Sheet("19OC", "NUMERO OP", 999); Sheet("VENTAS ", "NUMERO_OP", 25);
        using var bytes = new MemoryStream(); workbook.Write(bytes, true);
        var data = ReportExcel.ReadSales(bytes.ToArray(), Guid.NewGuid(), "Informe de prueba.xlsx", "hash-de-prueba", true);
        Assert.Equal(25m, Assert.Single(data.Preparation!.Rows).Amount);
        Assert.Equal("VENTAS ", Assert.Single(data.Details).Sheet);
    }
    [Theory]
    [InlineData("NUMERO_OP", "NOMBRE", false)]
    [InlineData("NUMERO_OP", "FECHA", true)]
    public void Known_header_alias_is_supported_but_a_mislabeled_client_is_not_guessed(string opHeader, string clientHeader, bool pending)
    {
        using var workbook = new XSSFWorkbook(); var sheet = workbook.CreateSheet("VENTAS"); var header = sheet.CreateRow(2);
        for (var c = 0; c < ReportExcel.OutputHeaders.Length; c++) header.CreateCell(c + 1).SetCellValue(ReportExcel.OutputHeaders[c]);
        header.GetCell(1).SetCellValue(opHeader); header.GetCell(5).SetCellValue(clientHeader);
        var row = sheet.CreateRow(3); string[] values = ["123", "FE01", "900", "2026-10-08", "Cliente de prueba", "30", "25", "Referencia", "Línea de prueba", "Asesora de prueba"];
        for (var c = 0; c < values.Length; c++) row.CreateCell(c + 1).SetCellValue(values[c]);
        using var bytes = new MemoryStream(); workbook.Write(bytes, true);
        var data = ReportExcel.ReadSales(bytes.ToArray(), Guid.NewGuid(), "Informe de prueba.xlsx", "hash-de-prueba", true);
        Assert.True(data.ImportedFinalWorkbook); Assert.Equal("123", Assert.Single(data.Preparation!.Rows).Op);
        Assert.Equal(pending, ReportReviewPolicy.Summary(data).PendingCases > 0);
        if (pending) Assert.Equal("", data.Preparation.Rows[0].Client);
    }
    [Fact]
    public void Final_excel_preserves_row_multiplicity_and_requires_review_of_missing_values()
    {
        using var workbook = new XSSFWorkbook(); var sheet = workbook.CreateSheet("VENTAS ");
        var header = sheet.CreateRow(2);
        for (var c = 0; c < ReportExcel.OutputHeaders.Length; c++) header.CreateCell(c + 1).SetCellValue(ReportExcel.OutputHeaders[c]);
        void Row(int index, string type, bool amount, double date)
        {
            var row = sheet.CreateRow(index); string[] values = ["123", type, "900", "", "Cliente de prueba", "30", "", "Referencia", "Línea de prueba", "Asesora de prueba"];
            for (var c = 0; c < values.Length; c++) row.CreateCell(c + 1).SetCellValue(values[c]);
            row.GetCell(4).SetCellValue(date); if (amount) row.GetCell(7).SetCellValue(25);
        }
        Row(3, "FE01", true, 46300); Row(4, "", false, 142); Row(5, "RM01", true, 46300);
        using var bytes = new MemoryStream(); workbook.Write(bytes, true);
        var data = ReportExcel.ReadSales(bytes.ToArray(), Guid.NewGuid(), "Informe de prueba.xlsx", "hash-de-prueba", true);
        Assert.True(data.ImportedFinalWorkbook);
        Assert.Equal(3, data.Preparation!.Rows.Count);
        Assert.Equal(3, data.Details.Count);
        var unknown = data.Preparation.Rows[1];
        Assert.Null(unknown.Amount); Assert.Equal("", unknown.Date); Assert.Equal("", unknown.Factura);
        Assert.True(data.Details[1].SourceAmountMissing);
        Assert.True(data.Preparation.Rows[2].IsRemission);
        Assert.True(ReportReviewPolicy.Summary(data).PendingCases > 0);
        Assert.False(ReportReviewPolicy.IsApproved(data.Preparation, 1));
        ReportInvoicePolicy.ApplyDefaults(data);
        Assert.Equal("", unknown.Factura);
    }
}
