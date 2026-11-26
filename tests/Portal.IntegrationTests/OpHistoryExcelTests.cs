using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.IntegrationTests;

public sealed class OpHistoryExcelTests
{
    private static readonly string[] OptionalHeaders = ["OC", "TIPO", "F. ENTREGA"];

    private static byte[] Workbook(string[] headers)
    {
        using var book = new XSSFWorkbook();
        var sheet = book.CreateSheet("Histórico ficticio");
        var header = sheet.CreateRow(0);
        var row = sheet.CreateRow(1);
        for (var c = 0; c < headers.Length; c++)
        {
            header.CreateCell(c).SetCellValue(headers[c] + " ");
            row.CreateCell(c).SetCellValue(headers[c] switch
            {
                "OP" => "000450",
                "CLIENTE" => "Cliente ficticio",
                "REFERENCIA" => "Referencia ficticia",
                "PRODUCTO" => "Producto distinto de la referencia",
                "F. INGRESO" or "F. ENTREGA" => "2026-10-29",
                "CANTIDAD" => "12",
                "VALOR UNITARIO" => "1250.5",
                "VALOR TOTAL" => "15006",
                _ => "Dato " + headers[c]
            });
        }
        using var stream = new MemoryStream();book.Write(stream, true);return stream.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Import_maps_present_headers_without_shifting_fields_when_optional_columns_are_absent(int omittedMask)
    {
        var omitted = OptionalHeaders.Where((_, i) => (omittedMask & (1 << i)) != 0).ToArray();
        var source = Workbook(ReportExcel.OpHeaders.Except(omitted).ToArray());
        var (row, data) = Assert.Single(ReportExcel.ReadOps(source, allowIncomplete: true));
        Assert.Equal(2, row);
        Assert.Equal(21, data.Cells.Length);
        Assert.Equal("000450", data.Cells[0]);
        Assert.Equal("2026-10-29", data.Cells[1]);
        Assert.Equal("Cliente ficticio", data.Cells[5]);
        Assert.Equal("Referencia ficticia", data.Cells[6]);
        Assert.Equal("Producto distinto de la referencia", data.Cells[9]);
        Assert.Equal("Dato CÓD VENDEDOR", data.Cells[16]);
        Assert.Equal("Dato VENDEDOR", data.Cells[17]);
        Assert.Equal(new[] { "12", "1250.5", "15006" }, data.Cells[18..]);
        foreach (var missing in omitted)
            Assert.Equal("", data.Cells[Array.IndexOf(ReportExcel.OpHeaders, missing)]);
        foreach (var present in OptionalHeaders.Except(omitted))
            Assert.NotEmpty(data.Cells[Array.IndexOf(ReportExcel.OpHeaders, present)]);
    }

    [Theory]
    [InlineData("OP")]
    [InlineData("CLIENTE")]
    [InlineData("REFERENCIA")]
    [InlineData("PRODUCTO")]
    [InlineData("CANTIDAD")]
    public void Import_rejects_missing_required_headers(string missing)
    {
        var bytes = Workbook(ReportExcel.OpHeaders.Except([missing]).ToArray());
        var error = Assert.Throws<ReportValidationException>(() => ReportExcel.ReadOps(bytes, allowIncomplete: true));
        Assert.Contains("No se encontraron las columnas", error.Message);
    }

    [Fact]
    public void Import_rejects_duplicate_named_columns_instead_of_choosing_one()
    {
        var bytes = Workbook([.. ReportExcel.OpHeaders, "REFERENCIA"]);
        var error = Assert.Throws<ReportValidationException>(() => ReportExcel.ReadOps(bytes, allowIncomplete: true));
        Assert.Contains("encabezado repetido", error.Message);
    }

    [Fact]
    public void Import_still_rejects_a_displaced_reference_pair()
    {
        var headers = ReportExcel.OpHeaders.ToArray();
        (headers[5], headers[9]) = (headers[9], headers[5]);
        var error = Assert.Throws<ReportValidationException>(() => ReportExcel.ReadOps(Workbook(headers), allowIncomplete: true));
        Assert.Contains("CLIENTE/REFERENCIA", error.Message);
    }

    [Fact]
    public void Strict_legacy_reader_still_requires_the_full_template()
    {
        var bytes = Workbook(ReportExcel.OpHeaders.Except(OptionalHeaders).ToArray());
        Assert.Throws<ReportValidationException>(() => ReportExcel.ReadOps(bytes));
        Assert.Single(ReportExcel.ReadOps(Workbook(ReportExcel.OpHeaders)));
    }
}
