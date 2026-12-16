using NPOI.SS.UserModel;
using NPOI.SS.Util;
using NPOI.XSSF.UserModel;
using Portal.Application.Financial.Commissions;

namespace Portal.Infrastructure.Financial.Commissions;

internal static class CommissionExcelExport
{
    public static byte[] Create(CommissionView view)
    {
        var report = view.Calculation!;
        using var book = new XSSFWorkbook();
        var heading = book.CreateCellStyle();
        var font = book.CreateFont();
        font.IsBold = true;
        heading.SetFont(font);
        heading.FillForegroundColor = IndexedColors.LightCornflowerBlue.Index;
        heading.FillPattern = FillPattern.SolidForeground;
        var amount = book.CreateCellStyle();
        amount.DataFormat = book.CreateDataFormat().GetFormat("#,##0.00");
        var ratio = book.CreateCellStyle();
        ratio.DataFormat = book.CreateDataFormat().GetFormat("0.00%");
        var dates = book.CreateCellStyle();
        dates.DataFormat = book.CreateDataFormat().GetFormat("dd/mm/yyyy");
        var files = report.Sources.ToDictionary(file => file.Id);
        string Location(CommissionOrigin origin) =>
            $"{files.GetValueOrDefault(origin.FileId)?.Name ?? origin.FileId.ToString()} / {origin.Sheet} / {origin.Row}";
        string[] detailColumns = ["Factura", "Cliente", "NIT", "Asesor", "Línea", "Fecha factura", "Vencimiento", "Pago total",
            "Crédito en días", "Condición", "Días de mora", "Valor venta", "IVA informado", "Total recaudado", "Total exigible", "Saldo a facturar",
            "Cumplimiento", "Tasa", "Comisión asesor", "Comisión Jefatura", "Estado", "Regla"];
        object?[] Detail(CommissionLine line) => [line.Invoice, line.Customer, line.Nit, line.Advisor, line.Line, line.Issued,
            line.Due, line.PaidOn, line.Term, line.Credit is null ? null : line.Credit == true ? "Crédito" : "Contado", line.DaysLate, line.Sale, line.Tax, line.Collected,
            line.Receivable, line.Balance, Percent.Of(line.Attainment), Percent.Of(line.Rate / 100), line.Commission,
            line.ChiefCommission, line.State, line.Rule];
        Csv("Liquidación", ["Período", "Estado", "Comisión asesores", "Comisión Jefatura", "Total"],
            [[view.Month.ToString("yyyy-MM"), view.Status, report.Lines.Sum(line => line.Commission),
                report.Totals.Sum(row => row.ChiefCommission), report.Totals.Sum(row => row.Commission + row.ChiefCommission)]]);
        Csv("Resumen por asesor", ["Asesor", "Ventas netas", "Ventas Mes", "Meta", "Cumplimiento", "Recaudado",
                "Comisión asesor", "Comisión Jefatura"],
            report.Totals.Select(row => new object?[] { row.Advisor, row.Sales, row.CommercialSales, row.Target, Percent.Of(row.Attainment),
                row.Collections, row.Commission, row.ChiefCommission }));
        Csv("Detalle por factura", detailColumns, report.Lines.Select(Detail));
        Csv("Pendientes y no aplicables", detailColumns,
            report.Lines.Where(line => line.State is not ("Liquidada" or "Sin comisión")).Select(Detail));
        Csv("Resumen por línea", ["Línea", "Facturas", "Recaudado", "Comisión asesor", "Comisión Jefatura"],
            report.Lines.Where(line => line.State is "Liquidada" or "Sin comisión").GroupBy(line => line.Line)
                .Select(group => new object?[] { group.Key, group.Count(), group.Sum(line => line.Collected),
                    group.Sum(line => line.Commission), group.Sum(line => line.ChiefCommission) }));
        Csv("Ventas del período", ["Tipo", "Documento", "Fecha", "Asesor", "Cuenta", "Proyecto", "Línea", "Tercero", "Débitos",
                "Créditos", "Estado", "Origen"],
            report.Sales.Select(row => new object?[] { row.Sale.Type, row.Sale.Number, row.Sale.Day, row.Advisor, row.Sale.Account,
                row.Sale.Project, row.Line, row.Sale.Customer, row.Sale.Debits, row.Sale.Credits, row.State, Location(row.Sale.Origin) }));
        Csv("Recaudos", ["Factura", "RC", "Recaudo", "Valor de venta origen", "Importe RC origen", "Concepto factura", "Concepto RC", "Origen"],
            report.Lines.SelectMany(line => line.Receipts.Select(receipt => new object?[] { line.Invoice, receipt.Receipt, receipt.Collected,
                receipt.Sale, receipt.Amount, receipt.InvoiceDetail, receipt.ReceiptDetail, Location(receipt.Origin) })));
        Csv("Novedades", ["Clase", "Referencia", "Detalle", "Pendiente", "Resolución", "Motivo", "Origen"],
            report.Reviews.SelectMany(row => row.Origins.DefaultIfEmpty().Select(origin => new object?[]
                { row.Kind, row.Label, row.Detail, row.Blocking ? "Sí" : "No", row.Decision?.Action, row.Decision?.Reason,
                    origin is null ? null : Location(origin) })));
        Csv("Metas", ["Asesor", "Meta mensual", "Jefatura", "Otros nombres en los Excel"],
            view.Settings.Advisors.Select(advisor => new object?[] { advisor.Name, advisor.Target,
                advisor.Chief ? "Sí" : "No", string.Join("; ", advisor.Aliases) }));
        Csv("Tablas de comisión", ["Asesor", "Jefatura", "Línea", "Condición", "Banda desde", "Al día", "Primer tramo", "Segundo tramo",
                "Último tramo"], view.Settings.Advisors.SelectMany(advisor => advisor.Bands.Select(band =>
            new object?[] { advisor.Name, advisor.Chief ? "Sí" : "No", band.Line, band.Credit ? "Crédito" : "Contado",
                Percent.Of(band.Minimum / 100m), Percent.Of(band.OnTime / 100), Percent.Of(band.Early / 100),
                Percent.Of(band.Late / 100), Percent.Of(band.Final / 100) })));
        Csv("Archivos de origen", ["Archivo", "Insumos", "SHA-256"], view.Files.Concat(report.Sources).DistinctBy(file => file.Id).Select(file =>
            new object?[] { file.Name, string.Join(", ", file.Kinds), file.Hash }));
        using var content = new MemoryStream();
        book.Write(content, true);
        return content.ToArray();

        void Csv(string title, string[] columns, IEnumerable<object?[]> records)
        {
            var sheet = book.CreateSheet(title);
            var header = sheet.CreateRow(0);
            for (var index = 0; index < columns.Length; index++)
            {
                var cell = header.CreateCell(index);
                cell.SetCellValue(columns[index]);
                cell.CellStyle = heading;
                sheet.SetColumnWidth(index, Math.Clamp(columns[index].Length + 6, 16, 36) * 256);
            }
            var rowIndex = 1;
            foreach (var record in records)
            {
                var row = sheet.CreateRow(rowIndex++);
                for (var index = 0; index < record.Length; index++)
                {
                    var value = record[index];
                    if (value is null) continue;
                    var cell = row.CreateCell(index);
                    switch (value)
                    {
                        case DateOnly date:
                            cell.SetCellValue(date.ToDateTime(TimeOnly.MinValue)); cell.CellStyle = dates; break;
                        case Percent percent:
                            cell.SetCellValue((double)percent.Value); cell.CellStyle = ratio; break;
                        case decimal money:
                            cell.SetCellValue((double)money); cell.CellStyle = amount; break;
                        case int number:
                            cell.SetCellValue(number); break;
                        default:
                            cell.SetCellValue(value.ToString()); break;
                    }
                }
            }
            sheet.CreateFreezePane(0, 1);
            if (rowIndex > 1) sheet.SetAutoFilter(new CellRangeAddress(0, rowIndex - 1, 0, columns.Length - 1));
        }
    }

    private sealed record Percent(decimal Value)
    {
        public static Percent? Of(decimal? value) => value is { } percent ? new(percent) : null;
    }
}
