using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Portal.Application.Commercial.Reports;

namespace Portal.Application.Commercial.SalesControl;

public static partial class SalesControlEngine
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static readonly string[] Statuses = ["Planta", "Inventario", "Entregado", "Pendiente de Facturar"];
    public const string ImportedCutMessage = "El Control conserva la base histórica del Excel y actualiza sus saldos con las variaciones de facturación conciliada. No admite reconstrucciones parciales. El seguimiento y las previsiones se editan por OP.";
    public static void RequireRebuildable(IEnumerable<ControlSource> sources)
    {
        if (sources.Any(s => s.Kind == "control-import")) throw new ReportValidationException(ImportedCutMessage, 409);
    }
    public static string Key(string? value) => value?.Trim() ?? "";
    public static decimal? Planned(ControlRow row, string month) => row.Forecast.FirstOrDefault(f => f.Month == month)?.Amount
        ?? row.Calculated.SourcePlans.FirstOrDefault(p => p.Month == month && p.Issue is null)?.Amount;
    public static string DocumentType(string? type) => type?.Trim().ToUpperInvariant() is "F01" ? "FE01" : type?.Trim().ToUpperInvariant() ?? "";
    public static bool Invoice(string type) => DocumentType(type) is "FE01" or "FE02" or "FE03";
    public static bool Remission(string type) => DocumentType(type) is "RM01" or "RM02";
    [GeneratedRegex(@"^\d{4}-(0[1-9]|1[0-2])$")]
    private static partial Regex MonthPattern();
    public static bool Month(string value) => value is not null && MonthPattern().IsMatch(value) && int.Parse(value[..4], CultureInfo.InvariantCulture) is >= 2000 and <= 2100;
    public static string Fingerprint<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Json))));

    // A report may contain several legitimate parts of one document. Compare
    // the complete multiset across reports; never distinct merely by amount.
    public static ControlDocument[] EffectiveDocuments(IEnumerable<ControlDocument> documents)
    {
        var result = new List<ControlDocument>();
        foreach (var group in documents.GroupBy(d => JsonSerializer.Serialize(new[] { d.Op, DocumentType(d.Type), d.Number, d.Product, d.Date?.Year.ToString(CultureInfo.InvariantCulture) ?? "" })))
        {
            var reports = group.GroupBy(d => d.ReportId).OrderBy(g => g.Key).ToArray();
            string Signature(IEnumerable<ControlDocument> rows) => Fingerprint(rows.Select(d => JsonSerializer.Serialize(new { d.Op, Type = DocumentType(d.Type), d.Number, d.Date, d.Client, d.Product, d.Quantity, d.Amount, d.Balance }, Json)).Order(StringComparer.Ordinal).ToArray());
            if (reports.Select(Signature).Distinct().Count() > 1)
                throw new ReportValidationException($"Los informes seleccionados contienen versiones distintas del documento {group.First().Number}, OP {group.First().Op}. Selecciona su resultado vigente sin superponer versiones.");
            result.AddRange(reports[0]);
        }
        return result.OrderBy(d => d.Op, StringComparer.Ordinal).ThenBy(d => d.Type).ThenBy(d => d.Number).ThenBy(d => d.RowKey).ToArray();
    }
    public static Dictionary<string, ControlCalculated> Calculate(ControlSnapshot snapshot, IReadOnlyDictionary<string, ControlCalculated>? retained = null)
    {
        var documents = EffectiveDocuments(snapshot.Documents).Where(d => d.Op.Length > 0).ToLookup(d => d.Op, StringComparer.Ordinal);
        var months = snapshot.Monthly.Where(m => !m.IsRemission && Invoice(m.Type) && m.Date.HasValue)
            .SelectMany(m => m.Ops.Select(op => (Op: op, Month: m.Date!.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture))))
            .ToLookup(m => m.Op, StringComparer.Ordinal);
        var withoutDate = snapshot.Monthly.Where(m => !m.IsRemission && Invoice(m.Type) && m.Date is null)
            .SelectMany(m => m.Ops).ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<string, ControlCalculated>(StringComparer.Ordinal);
        var current = snapshot.Traffic.Select(t => t.Op).ToHashSet(StringComparer.Ordinal);
        var preserved = (retained ?? new Dictionary<string, ControlCalculated>()).Where(kv => !current.Contains(kv.Key) && kv.Value.IngressDate.HasValue)
            .Select(kv => new Portal.Application.Commercial.Trafico.TraficoRowDto(Guid.Empty, kv.Key, 0, kv.Value.IngressDate!.Value, "", "", default, kv.Value.Values));
        var orders = snapshot.Traffic.Concat(preserved).OrderBy(t => t.Op, StringComparer.Ordinal).ToArray();
        if (orders.Length > 25000) throw new ReportValidationException("El control admite hasta 25.000 OP, incluidas las conservadas.");
        foreach (var traffic in orders)
        {
            var parts = documents[traffic.Op].ToArray(); var invoices = parts.Where(d => Invoice(d.Type)).ToArray();
            var notes = new List<string>();
            if (parts.Any(d => !Invoice(d.Type) && !Remission(d.Type))) notes.Add("Hay documentos de otro tipo. Su efecto requiere definición en el reporte de origen.");
            if (invoices.Any(d => d.Amount is null || d.Number.Length == 0)) notes.Add("Hay facturas sin importe o número final.");
            if (snapshot.Selection.RmfcIds.Length == 0) notes.Add("No se seleccionaron resultados RMFC para calcular la facturación.");
            decimal? invoiced = notes.Count == 0 ? invoices.Sum(d => d.Amount!.Value) : null;
            decimal? pending = traffic.Values.OrderValue - invoiced;
            decimal? quantity = traffic.Values.UnitPrice is { } unit && unit != 0 && pending.HasValue ? pending.Value / unit : null;
            if (traffic.Values.OrderValue is null) notes.Add("Valor pedido no disponible en Tráfico.");
            if (traffic.Values.UnitPrice is null or 0) notes.Add("Cantidad pendiente sin calcular: falta un valor unitario aplicable distinto de cero.");
            if (withoutDate.Contains(traffic.Op)) notes.Add("Hay facturación mensual sin fecha final.");
            result.Add(traffic.Op, new(traffic.IngressDate, traffic.Values,
                invoices.Select(d => DocumentType(d.Type) + " " + d.Number).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
                months[traffic.Op].Select(m => m.Month).Distinct().Order().ToArray(), invoiced, pending, quantity, notes.ToArray(), current.Contains(traffic.Op)));
        }
        foreach (var pair in retained ?? new Dictionary<string, ControlCalculated>())
            if (!current.Contains(pair.Key) && !pair.Value.IngressDate.HasValue)
                result.TryAdd(pair.Key, pair.Value with { InTraffic = false,
                    Notes = [.. pair.Value.Notes, "La fecha de ingreso sigue pendiente de confirmar; se conserva el corte original."] });
        return result;
    }
    public static void Validate(ControlSave request)
    {
        if (!Statuses.Contains(request.Status) || request.Version < 1 || request.Observation is null || request.Observation.Length > 4000
            || request.Observation.Any(c => char.IsControl(c) && c is not '\n' and not '\r' and not '\t')
            || request.Forecast is null || request.Forecast.Length > 120 || request.Forecast.Any(f => f is null || !Month(f.Month) || f.Amount < 0 || f.Amount > 999999999999999m)
            || request.Forecast.Select(f => f.Month).Distinct().Count() != request.Forecast.Length)
            throw new ReportValidationException("Revisa el estado, la observación y las previsiones: meses válidos sin repetir e importes positivos o cero.");
    }
}
