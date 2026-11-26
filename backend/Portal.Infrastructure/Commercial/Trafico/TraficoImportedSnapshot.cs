using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Trafico;

// Compatibility projection for the immutable initial workbook. It never rewrites
// source JSON, dates, manual edits or events. Tráfico has shared report-view scope;
// private batch downloads retain their existing owner checks.
public sealed class TraficoImportedSnapshot(ApplicationDbContext db)
{
    private bool loaded;
    private string file = "";
    private DateOnly? through;
    private TraficoSourceRow[] rows = [];
    private Dictionary<(string Op, string Sheet, int Row), TraficoSourceRow> originals = [];
    private static readonly JsonSerializerOptions Json = new(TraficoEngine.Json)
        { NumberHandling = JsonNumberHandling.AllowReadingFromString };

    public async Task Load(CancellationToken ct)
    {
        if (loaded) return;
        var batch = await db.Set<TraficoBatch>().AsNoTracking().Where(b => b.Kind == "legacy-traffic" && b.State == "Imported")
            .OrderByDescending(b => b.CreatedAt).ThenBy(b => b.Id)
            .Select(b => new { b.FileName, b.RowsJson }).FirstOrDefaultAsync(ct);
        if (batch is not null)
        {
            file = batch.FileName;
            using var document = JsonDocument.Parse(batch.RowsJson);
            if (document.RootElement.GetArrayLength() > 25000) throw new InvalidOperationException("Imported traffic snapshot exceeds its row budget.");
            rows = document.RootElement.EnumerateArray().Select(element =>
            {
                var row = element.Deserialize<TraficoSourceRow>(Json)!;
                var state = element.TryGetProperty("status", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                decimal? total = decimal.TryParse(row.Original.GetValueOrDefault("I"), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var amount) ? amount : null;
                return row with { Op = row.Op.Trim(), File = file, SourceState = state, OrderValue = total };
            }).ToArray();
            originals = rows.ToDictionary(r => (r.Op, r.Sheet, r.Row));
            var receipt = await db.AuditEvents.AsNoTracking().Where(a => a.Action == "commercial.initial_real_import")
                .OrderByDescending(a => a.OccurredAt).Select(a => a.Metadata).FirstOrDefaultAsync(ct);
            if (receipt is not null)
            {
                using var meta = JsonDocument.Parse(receipt);
                if (meta.RootElement.TryGetProperty("trafficCutoff", out var cutoff)
                    && DateOnly.TryParseExact(cutoff.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) through = day;
            }
        }
        loaded = true;
    }

    public Dictionary<string, TraficoSourceRow[]> Sources(TraficoEntry entry)
    {
        var sources = JsonSerializer.Deserialize<Dictionary<string, TraficoSourceRow[]>>(entry.SourcesJson, TraficoEngine.Json)!;
        if (sources.TryGetValue("retained", out var retained) && retained.Length > 0
            && retained.All(r => r.File == file && originals.ContainsKey((entry.Op, r.Sheet, r.Row))))
        {
            sources["snapshot"] = retained.Select(r => originals[(entry.Op, r.Sheet, r.Row)]).ToArray();
            sources.Remove("retained");
        }
        return sources;
    }

    private async Task<HashSet<string>> Tracked(CancellationToken ct) => (await db.Set<TraficoEntry>().AsNoTracking()
        .Where(e => e.IsTracked).Select(e => e.Op).ToArrayAsync(ct)).ToHashSet(StringComparer.Ordinal);

    public string[] OpsWithStatus(string status) => rows.GroupBy(r => r.Op, StringComparer.Ordinal)
        .Where(g =>
        {
            var values = g.Select(r => r.SourceStatus).Distinct(StringComparer.Ordinal).ToArray();
            var literal = values.Length > 1 ? "Ver partidas" : string.IsNullOrEmpty(values[0]) ? "Sin estado en el informe" : values[0];
            return literal == status;
        }).Select(g => g.Key).ToArray();

    public async Task<TraficoSourceSummary?> Summary(CancellationToken ct)
    {
        await Load(ct);
        if (rows.Length == 0) return null;
        var tracked = await Tracked(ct);
        var groups = rows.GroupBy(r => r.Op, StringComparer.Ordinal).ToArray();
        var missing = groups.Where(g => !tracked.Contains(g.Key)).ToArray();
        var statuses = groups.Select(g => g.Select(r => r.SourceStatus).Distinct(StringComparer.Ordinal).ToArray())
            .Select(s => s.Length > 1 ? "Ver partidas" : string.IsNullOrEmpty(s[0]) ? "Sin estado en el informe" : s[0])
            .GroupBy(s => s, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new TraficoSourceStatusCount(g.Key, g.Count())).ToArray();
        return new(file, through, rows.Length, groups.Length, groups.Count(g => tracked.Contains(g.Key)),
            missing.Length, missing.Sum(g => g.Count()), rows.Length - groups.Length, statuses);
    }

    public async Task<TraficoSourceIssue[]> Issues(CancellationToken ct)
    {
        await Load(ct);
        var tracked = await Tracked(ct);
        return rows.GroupBy(r => r.Op, StringComparer.Ordinal).Where(g => !tracked.Contains(g.Key)).OrderBy(g => g.Min(r => r.Row))
            .Select(g => new TraficoSourceIssue(g.Key, "Fecha de ingreso por revisar; no se asignó una fecha de carga.",
                g.Select(r => r with { Original = r.Original.Where(k => k.Key == "B").ToDictionary() }).ToArray())).ToArray();
    }
}
