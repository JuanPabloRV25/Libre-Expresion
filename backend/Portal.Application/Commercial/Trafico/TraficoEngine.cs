using System.Text.Json;
using Portal.Application.Commercial.Reports;

namespace Portal.Application.Commercial.Trafico;

public static class TraficoEngine
{
    public static readonly TraficoStatusGroup[] StatusGroups =
    [
        new("preparacion", "Preparación", ["PDE PLANEACION", "PDTE DE APROBACION", "ESPERANDO MATERIAL"]),
        new("produccion", "Producción", ["PROGRAMADO PARA IMPRESIÓN", "EN TERMINADOS", "TROQUELANDO", "DESBASURANDO", "PEGANDO"]),
        new("entrega", "Despacho y entrega", ["LISTO PARA DESPACHO", "INVENTARIO ENTREGA PARCIAL", "ENTREGADO"]),
        new("novedades", "Novedades", ["EN REPROCESO", "ANULADA", "POR CONFIRMAR"])
    ];
    public static readonly string[] Statuses = StatusGroups.SelectMany(group => group.Statuses).ToArray();
    public static readonly string[] Kinds = ["infoprod", "remisiones", "ops"];
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static DateOnly ImportIngressDate(IEnumerable<TraficoSourceRow> rows)
    {
        var parts = rows.ToArray();
        var dates = parts.Select(row => row.ManagerIngress).Where(date => date.HasValue).Distinct().ToArray();
        var op = parts.FirstOrDefault()?.Op ?? "";
        if (dates.Length == 0 || dates.Any(date => date!.Value.Year is < 2000 or > 2100))
            throw new ReportValidationException($"La OP {op} no tiene una fecha de ingreso válida en F_INGRESO del informe. Revisa la fuente; no se usará la fecha de carga.");
        if (dates.Length > 1)
            throw new ReportValidationException($"La OP {op} tiene fechas de ingreso distintas entre sus partidas. Revisa F_INGRESO en el informe antes de incorporarlo.");
        return dates[0]!.Value;
    }

    // A source is a multiset: identical lines remain separate facts. Formatting,
    // filename and physical row positions do not change the business snapshot.
    public static string Signature(IEnumerable<TraficoSourceRow> rows) => string.Join("\n", rows.Select(row =>
        JsonSerializer.Serialize(row with { Sheet = "", Row = 0, File = "", Original = row.Original.OrderBy(item => item.Key).ToDictionary(item => item.Key, item => item.Value) }, Json)).Order(StringComparer.Ordinal));

    public static TraficoValues Resolve(Dictionary<string, TraficoSourceRow[]> sources, TraficoSourceRow[]? portal = null,
        DateOnly? productionOrderDelivery = null)
    {
        var groups = Groups(sources, portal);
        string Text(Func<TraficoSourceRow, string> select)
        {
            foreach (var group in groups)
            {
                var values = group.Select(select).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal).ToArray();
                if (values.Length > 1) return "Ver partidas";
                if (values.Length == 1) return values[0];
            }
            return "";
        }
        T? Value<T>(Func<TraficoSourceRow, T?> select) where T : struct
        {
            foreach (var group in groups)
            {
                var values = group.Select(select).Where(value => value.HasValue).Distinct().ToArray();
                if (values.Length > 1) return null;
                if (values.Length == 1) return values[0];
            }
            return null;
        }
        // The live production order owns this field. Imported reports and
        // historical/retained copies cannot override its current delivery date.
        var quantity = Value(row => row.Quantity); var unit = Value(row => row.UnitPrice);
        decimal? total = null;
        try { if (quantity.HasValue && unit.HasValue) total = checked(quantity.Value * unit.Value); }
        catch (OverflowException) { }
        // The snapshot's literal order value can differ from quantity × unit price.
        // Do not replace it with a calculation or a historical OP register value.
        if (sources.ContainsKey("snapshot") && !sources.Keys.Any(k => Kinds.Contains(k)))
            total = Value(row => row.OrderValue);
        return new(Text(row => row.Client), Text(row => row.Reference), Text(row => row.ProductCode), TraficoExecutive.Resolve(groups, new Dictionary<string, string>(), new Dictionary<string, string>()),
            productionOrderDelivery, quantity, unit, total, Value(row => row.ManagerIngress));
    }

    public static TraficoSourceRow[][] Groups(Dictionary<string, TraficoSourceRow[]> sources, TraficoSourceRow[]? portal = null)
        => sources.ContainsKey("snapshot")
            ? [sources.GetValueOrDefault("infoprod") ?? [], sources.GetValueOrDefault("remisiones") ?? [],
               sources.GetValueOrDefault("ops") ?? [], sources["snapshot"]]
            : [portal ?? [], sources.GetValueOrDefault("ops") ?? [], sources.GetValueOrDefault("infoprod") ?? [],
               sources.GetValueOrDefault("remisiones") ?? [], sources.GetValueOrDefault("retained") ?? []];

    public static string SourceStatus(Dictionary<string, TraficoSourceRow[]> sources)
    {
        var statuses = (sources.GetValueOrDefault("snapshot") ?? []).Select(r => r.SourceStatus)
            .Distinct(StringComparer.Ordinal).ToArray();
        return statuses.Length > 1 ? "Ver partidas" : statuses.FirstOrDefault() ?? "";
    }

    public static string DisplayStatus(string status, Dictionary<string, TraficoSourceRow[]> sources)
    {
        var snapshot = sources.GetValueOrDefault("snapshot") ?? [];
        if (snapshot.Length > 0 && snapshot.All(r => (r.SourceState ?? "POR CONFIRMAR") == status))
            return SourceStatus(sources) is { Length: > 0 } literal ? literal : "Sin estado en el informe";
        return status == "POR CONFIRMAR" ? "OK" : status;
    }
}
