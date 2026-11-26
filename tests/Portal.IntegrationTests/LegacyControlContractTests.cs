using NPOI.XSSF.UserModel;
using Portal.Infrastructure.Commercial.Reports;

namespace Portal.IntegrationTests;

public sealed class LegacyControlContractTests
{
    private static byte[] Workbook(bool shifted)
    {
        using var book=new XSSFWorkbook();
        var general=book.CreateSheet("OPS GENERAL"); var header=general.CreateRow(0); header.CreateCell(16).SetCellValue("FACTURAR EN NOVIEMBRE");
        var state=book.CreateSheet("PLANTA"); state.CreateRow(4).CreateCell(16).SetCellValue("FACTURAR EN OCTUBRE");
        foreach(var (sheet,index) in new[]{(general,1),(state,5)})
        {
            var r=sheet.CreateRow(index);r.CreateCell(1).SetCellValue("00123");r.CreateCell(4).SetCellValue("Cliente ficticio");
            r.CreateCell(5).SetCellValue("Referencia ficticia");r.CreateCell(7).SetCellValue(10);r.CreateCell(8).SetCellValue(10);
            r.CreateCell(9).SetCellValue(100);r.CreateCell(13).SetCellValue(20);r.CreateCell(15).SetCellValue(80);r.CreateCell(16).SetCellValue(50);
            r.CreateCell(3).SetCellValue("2026-11-13");
        }
        var rem=book.CreateSheet("REMISIONES");rem.CreateRow(0);
        var row=rem.CreateRow(1);row.CreateCell(0).SetCellValue("2026-08-25");row.CreateCell(1).SetCellValue("Cliente ficticio");
        row.CreateCell(2).SetCellValue("Referencia ficticia");row.CreateCell(3).SetCellValue("00123");
        var offset=shifted?1:0;if(shifted)row.CreateCell(4).SetCellValue(46259);
        row.CreateCell(4+offset).SetCellValue("RM01");row.CreateCell(5+offset).SetCellValue(5550);
        row.CreateCell(6+offset).SetCellValue(50000);row.CreateCell(7+offset).SetCellValue(1548000);row.CreateCell(8+offset).SetCellValue("NA");
        using var output=new MemoryStream();book.Write(output,true);return output.ToArray();
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Recognizes_the_per_row_schema_and_retains_type_number_quantity_and_amount(bool shifted)
    {
        var data=LegacyControlWorkbook.Read(Workbook(shifted),2026);var row=Assert.Single(data.Remissions);
        Assert.Equal("RM01",row.Source.McnTipoDoc);Assert.Equal("5550",row.Source.McnNumeDoc);
        Assert.Equal(50000m,row.Source.McnCantid);Assert.Equal(1548000m,row.Source.McnParciO);
        Assert.Equal("00123",row.Op);Assert.Equal("NA",row.Balance);
        var plans=LegacyControlWorkbook.Plans(data,"00123",new('a',64));Assert.Equal(2,plans.Length);
        Assert.All(plans,p=>{Assert.Null(p.Issue);Assert.Equal(50m,p.Amount);Assert.Equal(80m,p.Pending);});
        Assert.Equal(new DateOnly(2026,11,13),Assert.Single(data.General).Delivery);
    }
    [Fact]
    public void Source_reader_does_not_certify_forecast_against_a_different_financial_balance()
    {
        var data=LegacyControlWorkbook.Read(Workbook(false),2026);
        data=data with { General=data.General.Select(r=>r with {Pending=60,Invoiced=40}).ToArray() };
        var october=LegacyControlWorkbook.Plans(data,"00123",new('a',64)).Single(p=>p.Month=="2026-10");
        Assert.NotNull(october.Issue);
    }
    [Fact]
    public void A_blank_general_invoiced_field_uses_an_explicit_matching_state_amount_only_after_balance_reconciliation()
    {
        var data=LegacyControlWorkbook.Read(Workbook(false),2026);
        data=data with {General=data.General.Select(r=>r with {Invoiced=null}).ToArray()};
        Assert.Equal(20m,LegacyControlWorkbook.EffectiveInvoiced(data,data.General[0]));
        Assert.Null(LegacyControlWorkbook.Plans(data,"00123",new('a',64)).Single(p=>p.Month=="2026-10").Issue);
        data=data with {Plans=data.Plans.Select(r=>r with {Invoiced=null}).ToArray()};
        Assert.Null(LegacyControlWorkbook.EffectiveInvoiced(data,data.General[0]));
    }
}
