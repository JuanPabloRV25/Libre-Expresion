using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Rmfc;
using Portal.Domain.Commercial.SalesControl;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Reports;

public sealed record OriginalCellRecord(string Kind, string Source, string Sheet, int Row, string[] Fields);
public static class CommercialSourceContractVerification
{
    private static readonly JsonSerializerOptions Json=SalesControlEngine.Json;
    private static string Text(object? v) => v switch
    { null=>"", DateOnly d=>d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),decimal n=>n.ToString("0.############################",CultureInfo.InvariantCulture), _=>v.ToString()?.Trim()??"" };

    public static async Task<OriginalCellRecord[]> Read(ApplicationDbContext db, CancellationToken ct)
    {
        var records=new List<OriginalCellRecord>();
        void Add(string kind,string sha,string sheet,int row,params object?[] fields)=>records.Add(new(kind,sha,sheet,row,fields.Select(Text).ToArray()));
        var sources=await db.CommercialReportSources.AsNoTracking().ToArrayAsync(ct);
        var reports=await db.CommercialReports.AsNoTracking().ToArrayAsync(ct);
        foreach(var source in sources.Where(s=>s.Kind=="manager" && s.ReportId.HasValue))
        {
            var data=JsonSerializer.Deserialize<SalesReportData>(reports.Single(r=>r.Id==source.ReportId).DataJson,Json)!;
            if(data.Preparation is null)throw new InvalidOperationException("Monthly source preparation is absent.");
            foreach(var row in data.Preparation.Rows)
            {
                var detail=data.Details.Single(d=>row.DetailIds.Contains(d.Id));
                Add("monthly",source.Sha256,detail.Sheet,detail.SourceRow,row.Op,row.Factura,row.Number,row.Date,
                    row.Client,row.Term,row.Amount,detail.Detail,row.Line,row.Seller);
            }
        }
        foreach(var source in sources.Where(s=>s.Kind=="legacy-control"))
        {
            var report=await db.Set<CommercialRmfcReport>().AsNoTracking().SingleAsync(r=>r.OriginalSha256==source.Sha256 && r.OwnerUserId==source.OwnerUserId,ct);
            var data=JsonSerializer.Deserialize<RmfcReportData>(report.DataJson,Json)!;
            foreach(var row in data.OriginalRows)
            {
                Add("rmfc",source.Sha256,row.Sheet,row.ExcelRow,row.McnFecha,row.VinNombre,row.ProNombre,
                    row.SourceCells.GetValueOrDefault("D"),row.McnTipoDoc,row.McnNumeDoc,row.McnCantid,row.McnParciO,
                    row.SourceCells.GetValueOrDefault(row.SourceCells.GetValueOrDefault("F") is "RM01" or "FE01" ? "J":"I"));
                if (row.SourceCells.GetValueOrDefault("F") is "RM01" or "FE01")
                {
                    var result=data.Preparation!.Rows.Single(r=>r.SourceRowIds.SequenceEqual(new[]{row.Id}));
                    Add("rmfc-shifted-result",source.Sha256,row.Sheet,row.ExcelRow,result.Date,result.Client,result.Product,
                        result.Op,result.DocumentType,result.DocumentNumber,result.Quantity,result.Partial,result.Balance);
                }
            }
            var board=await db.Set<SalesControlBoard>().AsNoTracking().SingleAsync(b=>b.OwnerUserId==source.OwnerUserId,ct);
            var snapshot=JsonSerializer.Deserialize<ControlSnapshot>(board.SnapshotJson,Json)!;
            var canonical=LegacyControlWorkbook.Read(source.OriginalBytes,snapshot.SourceCutoff!.Value.Year);
            foreach(var part in canonical.General.Concat(canonical.Plans.Where(r=>r.Sheet!="OPS GENERAL")))
                Add("control-cell",source.Sha256,part.Sheet,part.Row,part.Op,part.Client,part.Reference,part.Delivery,
                    part.Quantity,part.UnitPrice,part.OrderValue,part.Invoiced,part.Pending,part.Forecast,part.Month,part.PendingQuantity);
            var rowNumbers=canonical.General.GroupBy(r=>r.Op).ToDictionary(g=>g.Key,g=>g.Min(r=>r.Row));
            foreach(var entry in await db.Set<SalesControlEntry>().AsNoTracking().Where(e=>e.BoardId==board.Id).ToArrayAsync(ct))
            {
                var c=JsonSerializer.Deserialize<ControlCalculated>(entry.CalculatedJson,Json)!;
                Add("control-projection",source.Sha256,"OPS GENERAL",rowNumbers[entry.Op],entry.Op,c.Values.Quantity,
                    c.Values.UnitPrice,c.Values.OrderValue,c.Invoiced,c.Pending,c.PendingQuantity);
            }
        }
        foreach(var batch in await db.Set<TraficoBatch>().AsNoTracking().Where(b=>b.Kind=="legacy-traffic" && b.State=="Imported").ToArrayAsync(ct))
        {
            var rows=JsonSerializer.Deserialize<TraficoSourceRow[]>(batch.RowsJson,Json)!;
            foreach(var row in rows)
            {
                var amount=decimal.TryParse(row.Original.GetValueOrDefault("I"),NumberStyles.Float,CultureInfo.InvariantCulture,out var total)?total:(decimal?)null;
                Add("traffic-source",batch.Sha256,row.Sheet,row.Row,row.Op,row.Client,row.Reference,row.Executive,
                    row.ManagerIngress,row.Delivery,row.Quantity,row.UnitPrice,amount,row.SourceStatus);
            }
        }
        return records.OrderBy(r=>r.Kind,StringComparer.Ordinal).ThenBy(r=>r.Source,StringComparer.Ordinal)
            .ThenBy(r=>r.Sheet,StringComparer.Ordinal).ThenBy(r=>r.Row).ToArray();
    }
}
