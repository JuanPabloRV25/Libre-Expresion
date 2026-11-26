using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Trafico;

// The immutable workbook already stored in PostgreSQL is the durable catalog.
// Cache only the small extracted dictionary, never Excel bytes or Identity users.
public sealed class TraficoSellerCatalog : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 32 });
    private readonly SemaphoreSlim gate = new(1, 1);
    public sealed record Catalog(bool Present, IReadOnlyDictionary<string, string> Names);

    public static Catalog Read(byte[] bytes)
    {
        using var workbook = ReportExcel.Open(bytes);
        var sheet = Enumerable.Range(0, workbook.NumberOfSheets).Select(workbook.GetSheetAt)
            .FirstOrDefault(s => s.SheetName.Trim().Equals("VENDEDORES", StringComparison.OrdinalIgnoreCase));
        if (sheet is null) return new(false, new Dictionary<string, string>());
        var rows = new List<(string Code, string Name)>();
        for (var index = 0; index <= Math.Min(15, sheet.LastRowNum); index++)
        {
            var header = sheet.GetRow(index); if (header is null) continue;
            var codeCol = header.Cells.FirstOrDefault(c => ReportExcel.Text(c).Trim().Equals("CODIGO", StringComparison.OrdinalIgnoreCase))?.ColumnIndex;
            var nameCol = header.Cells.FirstOrDefault(c => ReportExcel.Text(c).Trim().Equals("NOMBRE DEL VENDEDOR", StringComparison.OrdinalIgnoreCase))?.ColumnIndex;
            if (!codeCol.HasValue || !nameCol.HasValue) continue;
            if (sheet.LastRowNum > 25000) return new(true, new Dictionary<string, string>());
            for (var rowIndex = index + 1; rowIndex <= sheet.LastRowNum; rowIndex++)
            {
                var row = sheet.GetRow(rowIndex);
                var code = TraficoExecutive.Code(ReportExcel.Text(row?.GetCell(codeCol.Value)));
                var name = TraficoExecutive.Name(ReportExcel.Text(row?.GetCell(nameCol.Value)));
                if (code.Length is > 0 and <= 100) rows.Add((code, name));
            }
            break;
        }
        // Duplicate/conflicting codes are not resolved by physical row order.
        return new(true, rows.GroupBy(r => r.Code).ToDictionary(g => g.Key, g =>
        {
            var names = g.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return names.Length == 1 ? names[0] : "";
        }));
    }

    public async Task<IReadOnlyDictionary<string, string>> Current(ApplicationDbContext db, CancellationToken ct)
    {
        // Latest workbook containing the catalog wins, including intentional blanks.
        // A later OP-only workbook does not erase an earlier seller sheet.
        var offset = 0; string? currentKey = null;
        while (true)
        {
            var sources = await db.Set<CommercialReportSource>().AsNoTracking().Where(s => s.Kind == "ops")
                .OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id).Skip(offset).Take(20).Select(s => s.Id).ToArrayAsync(ct);
            if (currentKey is null && sources.Length > 0)
            {
                currentKey = "current:" + sources[0];
                if (cache.TryGetValue<Catalog>(currentKey, out var current)) return current!.Names;
            }
            foreach (var id in sources)
            {
                await gate.WaitAsync(ct);
                try
                {
                    if (cache.TryGetValue<Catalog>(currentKey!, out var resolved)) return resolved!.Names;
                    if (!cache.TryGetValue<Catalog>(id, out var catalog))
                    {
                        var bytes = await db.Set<CommercialReportSource>().AsNoTracking().Where(s => s.Id == id).Select(s => s.OriginalBytes).SingleAsync(ct);
                        catalog = Read(bytes);
                        cache.Set(id, catalog, new MemoryCacheEntryOptions { Size = 1, SlidingExpiration = TimeSpan.FromHours(1) });
                    }
                    if (catalog!.Present)
                    {
                        cache.Set(currentKey!, catalog, new MemoryCacheEntryOptions { Size = 1, SlidingExpiration = TimeSpan.FromHours(1) });
                        return catalog.Names;
                    }
                }
                finally { gate.Release(); }
            }
            if (sources.Length < 20)
            {
                var empty = new Catalog(false, new Dictionary<string, string>());
                if (currentKey is not null) cache.Set(currentKey, empty, new MemoryCacheEntryOptions { Size = 1, SlidingExpiration = TimeSpan.FromHours(1) });
                return empty.Names;
            }
            offset += sources.Length;
        }
    }
    public void Dispose() { cache.Dispose(); gate.Dispose(); }
}
