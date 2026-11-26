using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Portal.Application.Commercial.Rmfc;

public sealed record RmfcReferenceGroup(string Id, RmfcReferenceRow Value, RmfcReferenceRow[] Parts);
public sealed record RmfcPrimaryReferenceMatch(RmfcRow Row, RmfcReferenceRow Reference, decimal[] Quantities, RmfcReferenceGroup[] Alternatives);
public sealed record RmfcPrimaryReferenceMatches(Dictionary<Guid, RmfcPrimaryReferenceMatch> Matches,
    Dictionary<Guid, string> Reasons, HashSet<Guid> ConflictedRows);

// Shared identity/part matching for documents and OPs. Neither consumer relaxes
// date, document, identity, amount or quantity just to produce a match.
public static class RmfcPrimaryReferenceMatcher
{
    private sealed record Key(string Type, string Number, DateOnly? Date, string Client, string Product, decimal? Partial);
    private static string N(string? v) => RmfcEngine.Normalize(v);
    private static string D(string? v) => RmfcIdentifiers.DocumentNumber(v);
    private static string Hash(object v) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(v))));
    private static decimal? Total(IEnumerable<decimal> values) { try { return values.Sum(); } catch (OverflowException) { return null; } }
    public static bool Valid(RmfcReferenceRow r) => r.Date.HasValue && r.Quantity.HasValue && r.Partial.HasValue
        && N(r.Client).Length > 0 && N(r.Product).Length > 0 && N(r.DocumentType).Length > 0 && D(r.DocumentNumber).Length > 0;

    public static RmfcPrimaryReferenceMatches Find(RmfcReportData data, RmfcReferenceWorkbook reference)
    {
        var prepared = data.Preparation ?? throw new RmfcValidationException("El informe no tiene resultado guardado.");
        var rows = RmfcDocuments.Project(prepared, data.Decisions).Rows;
        string Sheet(RmfcReferenceRow r) => r.Sheet.Length > 0 ? r.Sheet : reference.Sheet;
        var originals = data.SourceRows.ToDictionary(r => r.Id);
        var invalid = reference.Rows.Where(r => !Valid(r)).Select(r => (N(r.DocumentType), D(r.DocumentNumber))).ToHashSet();
        var groups = reference.Rows.Where(r => Valid(r) && N(r.DocumentType).StartsWith("RM", StringComparison.Ordinal))
            .GroupBy(r => new { Sheet = Sheet(r), Type = N(r.DocumentType), Number = D(r.DocumentNumber), r.Date, Client = N(r.Client), Product = N(r.Product), Op = N(r.Op), Code = N(r.ProductCode) })
            .Select(g =>
            {
                var parts = g.OrderBy(r => r.ExcelRow).ToArray();
                var total = parts[0] with { Sheet = g.Key.Sheet, Quantity = Total(parts.Select(p => p.Quantity!.Value)), Partial = Total(parts.Select(p => p.Partial!.Value)), PartRows = parts.Select(p => p.ExcelRow).ToArray() };
                return new RmfcReferenceGroup(Hash(new { g.Key, total.PartRows }), total, parts);
            }).Where(g => g.Value.Quantity.HasValue && g.Value.Partial.HasValue).ToArray();
        var index = groups.GroupBy(g => new Key(N(g.Value.DocumentType), D(g.Value.DocumentNumber), g.Value.Date, N(g.Value.Client), N(g.Value.Product), g.Value.Partial))
            .ToDictionary(g => g.Key, g => g.ToArray());
        var matches = new Dictionary<Guid, RmfcPrimaryReferenceMatch>(); var reasons = new Dictionary<Guid, string>(); var conflicts = new HashSet<Guid>();
        foreach (var row in rows)
        {
            var parts = row.SourceRowIds.Where(originals.ContainsKey).Select(id => originals[id]).ToArray();
            var quantities = parts.All(p => p.McnCantid.HasValue) ? parts.Select(p => p.McnCantid!.Value).ToArray() : [];
            var explicitQuantity = data.Decisions.Rows.Any(d => d.RowId == row.Id && d.Fields.Contains("quantity"));
            var quantity = row.Quantity ?? (!explicitQuantity && quantities.Length > 0 ? Total(quantities) : null);
            var key = new Key(N(row.DocumentType), D(row.DocumentNumber), row.Date, N(row.Client), N(row.Product), row.Partial);
            if (invalid.Contains((key.Type, key.Number))) { reasons[row.Id] = "Este documento también tiene filas incompletas en el consolidado; requiere revisión."; continue; }
            var available = index.GetValueOrDefault(key, []);
            var candidates = available.Where(g => quantity.HasValue && g.Value.Quantity == quantity && (N(g.Value.ProductCode).Length == 0 || N(g.Value.ProductCode) == N(row.ProductCode))).ToArray();
            if (candidates.Length == 0) { reasons[row.Id] = available.Length > 0 ? "La cantidad o el código del producto no concuerdan con las filas de referencia." : "Ninguna hoja del archivo respalda completamente este registro."; continue; }
            if (candidates.Select(g => N(g.Value.Op)).Distinct().Count() != 1) { conflicts.Add(row.Id); reasons[row.Id] = "Las hojas discrepan en la OP de este registro."; continue; }
            var selected = candidates.OrderByDescending(g => Sheet(g.Value) == reference.Sheet).ThenBy(g => Sheet(g.Value), StringComparer.Ordinal).ThenBy(g => g.Value.ExcelRow).First().Value;
            if (N(row.Op).Length > 0 && N(selected.Op).Length > 0 && N(row.Op) != N(selected.Op)) { reasons[row.Id] = "La OP guardada y la del consolidado son diferentes; se conserva la corrección actual."; continue; }
            matches[row.Id] = new(row, selected, quantities, candidates);
        }
        foreach (var duplicate in matches.Values.SelectMany(m => m.Alternatives.Select(g => (g.Id, Match: m))).GroupBy(x => x.Id).Where(g => g.Count() > 1).ToArray())
            foreach (var item in duplicate) { matches.Remove(item.Match.Row.Id); conflicts.Add(item.Match.Row.Id); reasons[item.Match.Row.Id] = "Las mismas partidas de referencia corresponden a varios registros de entrada."; }
        return new(matches, reasons, conflicts);
    }
}
