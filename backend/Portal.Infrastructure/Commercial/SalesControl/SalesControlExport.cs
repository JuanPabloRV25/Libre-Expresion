using NPOI.XSSF.UserModel;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;
using Portal.Domain.Commercial.SalesControl;
using Portal.Domain.Commercial.Reports;
using Microsoft.EntityFrameworkCore;

namespace Portal.Infrastructure.Commercial.SalesControl;

public sealed partial class SalesControlService
{
    public async Task<byte[]> Export(int version, CancellationToken ct)
    {
        var user = await User(ReportPermissionCodes.Export, ct); await Gate.WaitAsync(ct);
        try
        {
            await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
            await Lock(ct); var board = await Board(user, ct) ?? throw new ReportValidationException("Actualiza el control antes de descargar.");
            if (board.Version != version) throw Changed();
            var snapshot = Read<ControlSnapshot>(board.SnapshotJson); await Access(snapshot.Sources, user, ct);
            var count = await db.Set<SalesControlEntry>().CountAsync(e => e.BoardId == board.Id, ct);
            if (count > 25000) throw new ReportValidationException("La descarga admite hasta 25.000 OP.");
            var entries = await db.Set<SalesControlEntry>().AsNoTracking().Where(e => e.BoardId == board.Id).OrderBy(e => e.Op).ToArrayAsync(ct);
            var billing = await SalesControlBilling.Read(db, user, board, entries.Select(Dto).ToArray(), ct);
            var rows = await Resolved(entries, ct, billing.Rows);
            using var book = new XSSFWorkbook(); var formats = book.CreateDataFormat();
            var number = book.CreateCellStyle(); number.DataFormat = formats.GetFormat("#,##0.########");
            var date = book.CreateCellStyle(); date.DataFormat = formats.GetFormat("dd/mm/yyyy");
            void Row(NPOI.SS.UserModel.ISheet sheet, int index, params object?[] values)
            {
                ct.ThrowIfCancellationRequested(); var row = sheet.CreateRow(index);
                for (var c = 0; c < values.Length; c++)
                {
                    var cell = row.CreateCell(c);
                    switch (values[c])
                    {
                        case decimal amount: cell.SetCellValue((double)amount); cell.CellStyle = number; break;
                        case int integer: cell.SetCellValue(integer); cell.CellStyle = number; break;
                        case DateOnly day: cell.SetCellValue(day.ToDateTime(TimeOnly.MinValue)); cell.CellStyle = date; break;
                        case null: break;
                        default: var text = values[c]!.ToString()!; cell.SetCellValue(text[..Math.Min(32767, text.Length)]); break;
                    }
                }
            }
            var months = rows.SelectMany(r => r.Forecast.Select(f => f.Month).Concat(r.Calculated.SourcePlans.Select(p => p.Month))).Distinct().Order().ToArray();
            string[] headers = ["Estado", "OP", "Ingreso", "Entrega estimada", "Cliente", "Referencia", "Ejecutivo comercial", "Cantidad pedida", "Valor unitario", "Valor pedido", "Facturas", "Meses facturados", "Observaciones", "Valor facturado", "Cantidad pendiente", "Pendiente de Facturar", "Datos de cálculo", "Presencia en Tráfico", .. months.Select(m => "Facturar en " + m)];
            void Table(string name, IEnumerable<ControlRow> records)
            {
                var sheet = book.CreateSheet(name); Row(sheet, 0, headers.Cast<object?>().ToArray()); var index = 1;
                foreach (var r in records)
                {
                    var c = r.Calculated; var v = c.Values;
                    Row(sheet, index++, [r.Status, r.Op, c.IngressDate, v.Delivery, v.Client, v.Reference, v.Executive, v.Quantity,
                        v.UnitPrice, v.OrderValue, string.Join(" / ", c.Invoices), string.Join(" / ", c.Months), r.Observation,
                        c.Invoiced, c.PendingQuantity, c.Pending, string.Join(" ", c.Notes), c.InTraffic ? "Vigente" : "Conservada de actualización anterior",
                        .. months.Select(m => (object?)SalesControlEngine.Planned(r, m))]);
                }
                sheet.CreateFreezePane(2, 1); sheet.SetAutoFilter(new(0, Math.Max(0, index - 1), 0, headers.Length - 1));
                for (var i = 0; i < headers.Length; i++) sheet.SetColumnWidth(i, (i is 4 or 5 or 12 or 16 ? 40 : 22) * 256);
            }
            Table("OPs General", rows);
            var planSource = book.CreateSheet("Origen de previsiones");
            Row(planSource, 0, "OP", "Mes", "Previsión de origen", "Saldo conciliado", "Hoja", "Filas", "Incidencia", "SHA256 original");
            var planIndex = 1;
            foreach (var row in rows) foreach (var plan in row.Calculated.SourcePlans)
                Row(planSource, planIndex++, row.Op, plan.Month, plan.Amount, plan.Pending, plan.Sheet,
                    string.Join(", ", plan.Rows), plan.Issue, plan.SourceSha256);
            foreach (var status in SalesControlEngine.Statuses) Table(status == "Pendiente de Facturar" ? "Pendiente de Facturar" : status, rows.Where(r => r.Status == status));
            var remissions = book.CreateSheet("Remisiones");
            Row(remissions, 0, "Fecha", "Cliente", "Producto", "OP", "Tipo documento", "Número documento", "Cantidad", "Valor parcial", "Saldo pendiente", "Informe", "Fila");
            var ops = rows.Select(row => row.Op).ToHashSet(StringComparer.Ordinal);
            var n = 1; foreach (var d in billing.Rmfc.Rows.Where(d => ops.Contains(d.Op)).Concat(snapshot.Documents.Where(d => !ops.Contains(d.Op)))) Row(remissions, n++, d.Date, d.Client, d.Product, d.Op, d.Type, d.Number, d.Quantity, d.Amount, d.Balance, d.ReportName, d.RowKey);
            var monthly = book.CreateSheet("Facturación Mes");
            Row(monthly, 0, "OP", "Tipo", "Número", "Fecha", "Cliente", "Valor", "Origen manual remisión", "Informe", "Fila");
            n = 1; foreach (var m in billing.Applied ? billing.Ledger : snapshot.Monthly) Row(monthly, n++, string.Join("/", m.Ops), m.Type, m.Number, m.Date, m.Client, m.Amount, m.IsRemission ? "Sí" : "No", m.ReportName, m.RowKey);
            if (billing.Applied && billing.Changed)
            {
                var original = book.CreateSheet("Facturación corte original");
                Row(original, 0, "OP", "Tipo", "Número", "Fecha", "Cliente", "Valor", "Origen manual remisión", "Informe", "Fila");
                n = 1; foreach (var m in snapshot.Monthly) Row(original, n++, string.Join("/", m.Ops), m.Type, m.Number, m.Date, m.Client, m.Amount, m.IsRemission ? "Sí" : "No", m.ReportName, m.RowKey);
            }
            var summary = book.CreateSheet("Resumen OPs"); Row(summary, 0, "Estado", "Importe pendiente", "Número de OP", "OP sin importe calculable");
            n = 1; foreach (var state in SalesControlEngine.Statuses) { var group = rows.Where(r => r.Status == state).ToArray(); Row(summary, n++, state, group.Sum(r => r.Calculated.Pending ?? 0), group.Length, group.Count(r => r.Calculated.Pending is null)); }
            Row(summary, n, "TOTAL", rows.Sum(r => r.Calculated.Pending ?? 0), rows.Length, rows.Count(r => r.Calculated.Pending is null));
            var history = book.CreateSheet("Seguimiento"); Row(history, 0, "OP", "Fecha UTC", "Usuario", "Estado", "Observación", "Previsión mensual", "Versión");
            var events = db.Set<SalesControlEvent>().AsNoTracking().Where(e => db.Set<SalesControlEntry>().Any(r => r.Id == e.EntryId && r.BoardId == board.Id));
            if (await events.CountAsync(ct) > 100000) throw new ReportValidationException("El historial supera 100.000 registros para esta descarga.");
            var names = rows.ToDictionary(r => r.Id, r => r.Op); n = 1;
            var usersById = await db.Users.Select(u => new { u.Id, Name = u.FirstName + " " + u.LastName }).ToDictionaryAsync(u => u.Id, u => u.Name, ct);
            await foreach (var item in events.OrderBy(e => e.OccurredAt).AsAsyncEnumerable().WithCancellation(ct))
                Row(history, n++, names[item.EntryId], item.OccurredAt.ToString("O"), usersById.GetValueOrDefault(item.ActorUserId) ?? "Usuario registrado", item.Status, item.Observation, item.ForecastJson, item.Version);
            var provenance = book.CreateSheet("Fuentes"); Row(provenance, 0, "Tipo", "Informe", "Identidad", "Versión"); n = 1;
            foreach (var source in billing.Rmfc.Sources.Concat(snapshot.Sources).DistinctBy(s => (s.Kind, s.Id))) Row(provenance, n++, source.Kind, source.Name, source.Id.ToString(), source.Version);
            Row(provenance, n++, "Tráfico", "Resultado final incorporado al control", "", ""); Row(provenance, n++, "Control", "Versión", board.Id.ToString(), board.Version); Row(provenance, n, "Actualizado UTC", board.UpdatedAt.ToString("O"));
            using var output = new MemoryStream(); book.Write(output, leaveOpen: true);
            if (tx is not null) await tx.CommitAsync(ct); return output.ToArray();
        }
        finally { Gate.Release(); }
    }
}
