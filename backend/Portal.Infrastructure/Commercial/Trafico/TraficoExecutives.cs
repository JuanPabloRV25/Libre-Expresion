using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using Portal.Application.Commercial.Reports;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Trafico;

public sealed class TraficoExecutives(ApplicationDbContext db, TraficoSellerCatalog catalogs, TraficoImportedSnapshot snapshot)
{
    private IReadOnlyDictionary<string, string>? names;
    private IReadOnlyDictionary<string, string>? catalog;

    public async Task<Dictionary<string, string>> ForOps(IReadOnlyDictionary<string, string> fallbacks, CancellationToken ct)
    {
        if (fallbacks.Count == 0) return [];
        var ops = fallbacks.Keys.ToArray();
        var stored = await db.Set<TraficoEntry>().AsNoTracking().Where(e => ops.Contains(e.Op))
            .Select(e => new TraficoEntry { Op = e.Op, SourcesJson = e.SourcesJson }).ToArrayAsync(ct);
        var entries = stored.Concat(ops.Except(stored.Select(e => e.Op), StringComparer.Ordinal).Select(op => new TraficoEntry
        {
            Op = op, SourcesJson = JsonSerializer.Serialize(new Dictionary<string, TraficoSourceRow[]> {
                ["retained"] = [new() { Op = op, Executive = fallbacks[op] }] }, TraficoEngine.Json)
        })).ToArray();
        return await Resolve(entries, await Masters(ops, ct), ct);
    }

    // Candidate selection is shared with consumers of saved traffic snapshots.
    // Exact matches are verified against the resolved visible values before paging.
    public async Task<IQueryable<string>?> Candidates(string term, CancellationToken ct)
    {
        var directory = await Directory(ct);
        var codes = directory.Users.Concat(directory.Catalog).Where(p => p.Value.ToUpperInvariant().Contains(term))
            .Select(p => p.Key.ToLowerInvariant()).Distinct().ToArray();
        if (codes.Length > 100) return null;
        var lower = term.ToLowerInvariant(); var word = term.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        var escaped = JsonSerializer.Serialize(word)[1..^1].ToUpperInvariant();
        var historical = OpRegisterProjectionQuery.ProjectedCurrent(db);
        var historicalOps = historical.Where(r => r.SearchKey.Contains(lower)).Select(r => r.Number)
            .Concat(historical.Where(ContainsAny<ProductionOrderReportRecord>(r => r.SearchKey, codes)).Select(r => r.Number));
        var ownerOps = db.ProductionOrders.Where(o => o.CustomerOrderNumber != null)
            .Join(db.Users, o => o.CommercialOwnerUserId, u => u.Id, (o, u) => new { o.CustomerOrderNumber, Name = u.FirstName + " " + u.LastName })
            .Where(o => o.Name.ToUpper().Contains(word)).Select(o => o.CustomerOrderNumber!);
        var codeJson = codes.Select(c => JsonSerializer.Serialize(c).ToUpperInvariant()).ToArray();
        var sourceCodeIds = db.Set<TraficoEntry>().Where(ContainsAny<TraficoEntry>(e => e.SourcesJson.ToUpper(), codeJson)).Select(e => e.Id);
        var existing = db.Set<TraficoEntry>().Where(e => e.Op.ToUpper().Contains(term) || e.Client.ToUpper().Contains(term) || e.Reference.ToUpper().Contains(term)
            || e.Executive.ToUpper().Contains(term) || e.Status.ToUpper().Contains(term) || e.Observation.ToUpper().Contains(term) || e.SourcesJson.ToUpper().Contains(word) || e.SourcesJson.ToUpper().Contains(escaped) || e.SourcesJson.Contains("\\u")
            || e.ManualValuesJson.ToUpper().Contains(word) || e.ManualValuesJson.ToUpper().Contains(escaped) || e.ManualValuesJson.Contains("\\u")
            || sourceCodeIds.Contains(e.Id)).Select(e => e.Op);
        return existing.Concat(historicalOps).Concat(ownerOps);
    }
    public async Task<(IReadOnlyDictionary<string, string> Users, IReadOnlyDictionary<string, string> Catalog)> Directory(CancellationToken ct)
    {
        if (names is null)
        {
            var users = await db.Users.AsNoTracking().Where(u => u.IsActive && u.AdvisorCode != null && u.AdvisorCode != "")
                .Select(u => new { Code = u.AdvisorCode, Name = u.FirstName + " " + u.LastName }).ToArrayAsync(ct);
            names = users.GroupBy(u => TraficoExecutive.Code(u.Code)).Where(g => g.Count() == 1)
                .Where(g => TraficoExecutive.Name(g.Single().Name).Length > 0)
                .ToDictionary(g => g.Key, g => TraficoExecutive.Name(g.Single().Name));
        }
        catalog ??= await catalogs.Current(db, ct);
        return (names, catalog);
    }

    public async Task<Dictionary<string, string>> Resolve(TraficoEntry[] entries, Dictionary<string, TraficoSourceRow[]> masters, CancellationToken ct)
    {
        await snapshot.Load(ct);
        var directory = await Directory(ct);
        var ops = entries.Select(e => e.Op).ToArray();
        var owners = await db.ProductionOrders.AsNoTracking().Where(o => o.CustomerOrderNumber != null && ops.Contains(o.CustomerOrderNumber))
            .Join(db.Users.AsNoTracking(), o => o.CommercialOwnerUserId, u => u.Id,
                (o, u) => new { Op = o.CustomerOrderNumber!, Owner = u.Id, Name = u.FirstName + " " + u.LastName }).ToArrayAsync(ct);
        var byOp = owners.GroupBy(o => o.Op).ToDictionary(g => g.Key, g => g.Select(o => o.Owner).Distinct().Count() == 1
            ? TraficoExecutive.Name(g.First().Name) : "");
        return entries.ToDictionary(e => e.Op, e =>
        {
            if (byOp.TryGetValue(e.Op, out var owner)) return owner;
            var sources = snapshot.Sources(e);
            if (sources.TryGetValue("snapshot", out var original) && !sources.Keys.Any(k => TraficoEngine.Kinds.Contains(k)))
            {
                var values = original.Select(r => r.Executive).Distinct(StringComparer.Ordinal).ToArray();
                return values.Length > 1 ? "Ver partidas" : values.FirstOrDefault() ?? "";
            }
            return TraficoExecutive.Resolve(TraficoEngine.Groups(sources, masters.GetValueOrDefault(e.Op)), directory.Users, directory.Catalog);
        });
    }

    public async Task<Dictionary<string, TraficoSourceRow[]>> Masters(string[] ops, CancellationToken ct)
    {
        if (ops.Length == 0) return [];
        var keys = ops.Select(ReportPreparationEngine.Identity).ToArray();
        var records = await OpRegisterProjectionQuery.ProjectedCurrent(db).Where(r => keys.Contains(r.NumberIdentity))
            .Select(r => r.DataJson).ToArrayAsync(ct);
        return records.Select(payload => JsonSerializer.Deserialize<OpRecordData>(payload)!).Select(data =>
        {
            string Cell(int index) => data.Cells.ElementAtOrDefault(index)?.Trim() ?? "";
            DateOnly? Date(int index) => DateOnly.TryParseExact(Cell(index), "yyyy-MM-dd", out var date) ? date : null;
            decimal? Number(int index) => decimal.TryParse(Cell(index), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;
            return new TraficoSourceRow { Op = Cell(0), File = "Informe OPs del portal", Client = Cell(5), Nit = Cell(4),
                Reference = Cell(6), ProductCode = Cell(8), AdvisorCode = Cell(16), Executive = Cell(17), Quantity = Number(18), UnitPrice = Number(19), Delivery = Date(15), ManagerIngress = Date(1) };
        }).Where(row => ops.Contains(row.Op, StringComparer.Ordinal)).GroupBy(row => row.Op).ToDictionary(group => group.Key, group => group.ToArray());
    }
    private static Expression<Func<T, bool>> ContainsAny<T>(Expression<Func<T, string>> field, string[] values)
    {
        Expression body = Expression.Constant(false);
        foreach (var value in values)
            body = Expression.OrElse(body, Expression.Call(field.Body, nameof(string.Contains), Type.EmptyTypes, Expression.Constant(value)));
        return Expression.Lambda<Func<T, bool>>(body, field.Parameters);
    }

}
