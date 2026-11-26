using System.Globalization;
using System.Text.Json;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;

namespace Portal.Application.Commercial.SalesDashboard;

public static class SalesDashboardEngine
{
    public const string Unassigned = "Sin asignar";
    private const decimal MaximumTarget = 999999999999999m;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static DashboardSettingsSave Normalize(string month, DashboardSettingsSave request)
    {
        if (!SalesControlEngine.Month(month) || request is null || request.Version < 0
            || request.MonthlyIds is null || request.MonthlyIds.Length > 100
            || request.MonthlyIds.Any(id => id == Guid.Empty)
            || request.MonthlyIds.Distinct().Count() != request.MonthlyIds.Length
            || request.SellerTargets is null || request.SellerTargets.Length > 120
            || request.ExcludedLines is null || request.ExcludedLines.Length > 120
            || !ValidTarget(request.Target))
            throw new ReportValidationException("Revisa el período, la versión, las fuentes y las metas del dashboard. Las metas admiten cero o importes positivos con hasta dos decimales.");

        if (request.SellerTargets.Any(t => t is null || !ValidName(t.Seller, 200) || !ValidTarget(t.Target))
            || request.ExcludedLines.Any(line => !ValidName(line, 160)))
            throw new ReportValidationException("Revisa los asesores y las líneas: nombres válidos y metas positivas, cero o sin definir.");
        var targets = request.SellerTargets.Select(t => new DashboardSellerTarget(t.Seller.Trim(), t.Target)).ToArray();
        var lines = request.ExcludedLines.Select(line => line.Trim()).ToArray();
        if (targets.Select(t => t.Seller).Distinct(Names).Count() != targets.Length
            || lines.Distinct(Names).Count() != lines.Length)
            throw new ReportValidationException("No repitas un asesor o una línea en la configuración del dashboard.");
        return request with
        {
            MonthlyIds = request.MonthlyIds.Order().ToArray(),
            SourceConfigurationIssue = null,
            SellerTargets = targets.OrderBy(t => t.Seller, Names).ToArray(),
            ExcludedLines = lines.Order(Names).ToArray()
        };
    }

    public static void Validate(string month, DashboardSettingsSave request) => Normalize(month, request);

    public static DashboardResult Calculate(DashboardSettingsDto settings, DashboardSource[] sources,
        DashboardSale[] sales, ControlRow[] controlRows, DateTimeOffset? controlUpdatedAt,
        bool hasControl, bool controlSourcesCurrent, bool projectionCovered = false)
    {
        if (settings is null) throw new ReportValidationException("Falta la configuración del dashboard.");
        var normalized = Normalize(settings.Month, new(settings.Version, settings.MonthlyIds,
            settings.Target, settings.SellerTargets, settings.ExcludedLines));
        settings = settings with { MonthlyIds = normalized.MonthlyIds, SellerTargets = normalized.SellerTargets, ExcludedLines = normalized.ExcludedLines };
        if (sources is null || sales is null || controlRows is null || sources.Length > 100
            || sales.Length > 100000 || controlRows.Length > 25000
            || sources.Any(s => s is null || s.Id == Guid.Empty || s.Version < 1)
            || sources.Select(s => s.Id).Distinct().Count() != sources.Length
            || !sources.Select(s => s.Id).Order().SequenceEqual(settings.MonthlyIds)
            || sales.Any(s => s is null || !settings.MonthlyIds.Contains(s.ReportId))
            || controlRows.Any(r => r is null || r.Calculated is null || r.Forecast is null)
            || (!hasControl && controlRows.Length > 0)
            || controlRows.Select(r => Key(r.Op)).Distinct(StringComparer.Ordinal).Count() != controlRows.Length)
            throw new ReportValidationException("Las fuentes del dashboard no forman un conjunto válido o superan sus límites. Vuelve a seleccionar los resultados vigentes.");
        try { return CalculateCore(settings, sources, sales, controlRows, controlUpdatedAt, hasControl, controlSourcesCurrent, projectionCovered); }
        catch (OverflowException)
        {
            throw new ReportValidationException("Los importes del dashboard exceden el rango de cálculo permitido. Revisa los resultados de origen.");
        }
    }

    private static DashboardResult CalculateCore(DashboardSettingsDto settings, DashboardSource[] sources,
        DashboardSale[] sales, ControlRow[] controlRows, DateTimeOffset? controlUpdatedAt,
        bool hasControl, bool controlSourcesCurrent, bool projectionCovered)
    {
        var effective = EffectiveSales(sales);
        var excluded = settings.ExcludedLines.ToHashSet(Names);
        var hasSources = sources.Length > 0;
        bool Current(DashboardSale sale) => sale.SourceMonth is { } period ? period == settings.Month : sale.Date is { } date && Month(date) == settings.Month;
        bool Relevant(DashboardSale sale) => !Remission(sale) && sale.CancellationEvidence is null && (sale.SourceMonth is null && sale.Date is null || Current(sale));
        bool Base(DashboardSale sale) => !(excluded.Count > 0 && MissingName(sale.Line)) && !excluded.Contains(sale.Line);
        bool AmbiguousIdentity(DashboardSale sale) => sources.Length > 1
            && (sale.DocumentType.Length == 0 || sale.Number.Length == 0 || sale.Date is null);
        var facts = effective.Select(e =>
        {
            var sale = e.Sale;
            var included = !Remission(sale) && sale.CancellationEvidence is null && Current(sale);
            var reason = sale.CancellationEvidence is not null ? "Documento anulado en el informe de origen. " + sale.CancellationEvidence
                : Remission(sale) ? "Remisión excluida de ventas."
                : sale.Date is null ? sale.SourceMonth is null ? "Sin fecha final: no se puede asignar a este período." : "Sin fecha original informada; el período procede del informe mensual."
                : !Current(sale) ? "Fecha fuera del período seleccionado."
                : sale.Amount is null ? "Importe final no disponible."
                : AmbiguousIdentity(sale) ? "Identidad documental incompleta: no se puede comprobar la superposición entre informes."
                : excluded.Count > 0 && MissingName(sale.Line) ? "Línea sin asignar: su efecto en la base de cumplimiento está sin determinar."
                : excluded.Contains(sale.Line) ? "Línea excluida únicamente de la base de cumplimiento."
                : "";
            return new DashboardFactRow(sale, included, included && Base(sale), reason, e.Provenance.ToArray());
        }).ToArray();
        var relevant = effective.Select(e => e.Sale).Where(Relevant).ToArray();
        DashboardAmount Amount(IEnumerable<DashboardSale> rows, bool compliance)
        {
            decimal known = 0;
            var missing = 0;
            foreach (var sale in rows)
            {
                // An unassigned line cannot be silently classified by exclusion.
                var unknownLine = compliance && excluded.Count > 0 && MissingName(sale.Line);
                if (compliance && !unknownLine && excluded.Contains(sale.Line)) continue;
                if (sale.Date is null && sale.SourceMonth is null || sale.Amount is null || unknownLine) missing++;
                else
                {
                    known += sale.Amount.Value;
                    if (AmbiguousIdentity(sale)) missing++;
                }
            }
            return Aggregate(known, missing + (compliance && settings.SourceConfigurationIssue is not null ? 1 : 0), hasSources);
        }
        var total = Amount(relevant, false);
        var basis = Amount(relevant, true);
        var targets = settings.SellerTargets.ToDictionary(t => t.Seller, t => t.Target, Names);
        DashboardBreakdown Breakdown(string name, DashboardSale[] rows, bool seller)
        {
            var salesTotal = Amount(rows, false);
            var complianceBase = Amount(rows, true);
            var target = seller && targets.TryGetValue(name, out var value) ? value : null;
            return new(name, rows.Length, salesTotal, complianceBase, target,
                Compliance(settings.SellerComplianceUsesTotalSales ? salesTotal.Value : complianceBase.Value, target));
        }
        var sellerGroups = relevant.GroupBy(s => s.Seller, Names).ToDictionary(g => g.Key, g => g.ToArray(), Names);
        foreach (var target in targets.Keys) sellerGroups.TryAdd(target, []);
        var sellers = sellerGroups.OrderBy(g => g.Key, Names).Select(g => Breakdown(g.Key, g.Value, true)).ToArray();
        var lines = relevant.GroupBy(s => s.Line, Names).OrderBy(g => g.Key, Names)
            .Select(g => Breakdown(g.Key, g.ToArray(), false)).ToArray();

        var orders = controlRows.OrderBy(r => r.Op, StringComparer.Ordinal).Select(r => Forecast(r, settings.Month)).ToArray();
        var pending = Pending(controlRows, hasControl);
        static bool InProgress(ControlRow row) => row.Status is "Planta" or "Inventario" or "Pendiente de Facturar";
        var forecastOrders = orders.Where(o => InProgress(o.Row)).ToArray();
        var forecast = Aggregate(forecastOrders.Where(o => o.ForecastValid).Sum(o => o.ForecastAmount!.Value),
            forecastOrders.Count(o => !o.ForecastValid), hasControl)
            with { KnownCount = forecastOrders.Count(o => o.ForecastValid && o.ForecastAmount.HasValue) };
        var stateGroups = controlRows.GroupBy(r => string.IsNullOrWhiteSpace(r.Status) ? Unassigned : r.Status.Trim(), Names)
            .ToDictionary(g => g.Key, g => g.ToArray(), Names);
        if (hasControl) foreach (var status in SalesControlEngine.Statuses) stateGroups.TryAdd(status, []);
        var states = stateGroups.OrderBy(g => g.Key, Names)
            .Select(g => new DashboardStateTotal(g.Key, g.Value.Length, Pending(g.Value, hasControl))).ToArray();
        var controlMonth = controlUpdatedAt?.ToOffset(TimeSpan.FromHours(-5)).ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var sourcePlan = SourcePlanBalancesCovered(controlRows, settings.Month);
        // The legacy Control closes from C23 (= its compliance sales base),
        // not the separate gross total including lines excluded from that base.
        var projectionSales = sourcePlan ? basis : total;
        var projectionPeriod = controlMonth == settings.Month || sourcePlan && controlMonth is not null
            && string.CompareOrdinal(settings.Month, controlMonth) > 0;
        var canProject = hasControl && controlSourcesCurrent && projectionCovered && projectionPeriod
            && projectionSales.Complete && forecast.Complete;
        var projected = canProject ? projectionSales.Value + forecast.Value : null;
        var metrics = new DashboardMetrics(total, basis, settings.Target, Compliance(basis.Value, settings.Target),
            settings.Target is > 0 && basis.Value.HasValue ? basis.Value - settings.Target : null,
            pending, forecast, projected)
        {
            InProgress = Pending(controlRows.Where(InProgress), hasControl),
            ClosureEstimate = hasControl && controlSourcesCurrent && projectionCovered && projectionPeriod
                && projectionSales.Complete && forecastOrders.Any(o => o.ForecastValid && o.ForecastAmount.HasValue)
                ? new(projected, projectionSales.KnownSubtotal + forecast.KnownSubtotal, forecast.MissingCount, canProject) : null
        };
        var warnings = new List<DashboardWarning>();
        void Warn(string code, string message, int count) { if (count > 0) warnings.Add(new(code, message, count)); }
        Warn("NO_MONTHLY_SOURCES", "Selecciona informes mensuales finales para calcular las ventas. Sin fuentes no se presume un valor de cero.", hasSources ? 0 : 1);
        Warn("NO_CONTROL", "El Cuadro control de ventas aún no tiene un cálculo guardado. Los pendientes y las previsiones no están disponibles.", hasControl ? 0 : 1);
        Warn("COMPLIANCE_CONFIGURATION_REVIEW", "La clasificación de cumplimiento del Excel necesita revisión. Confirma las líneas incluidas en Metas y cumplimiento antes de calcular el porcentaje.", settings.SourceConfigurationIssue is null ? 0 : 1);
        Warn("CONTROL_SOURCES_STALE", "Las fuentes del Cuadro control de ventas cambiaron. Actualiza el cuadro antes de utilizar su cierre proyectado.", hasControl && !controlSourcesCurrent ? 1 : 0);
        Warn("CONTROL_CUTOFF_UNKNOWN", "El corte financiero del cuadro no está informado. La fecha de guardado no sustituye la fecha de los documentos.", hasControl && !controlUpdatedAt.HasValue ? 1 : 0);
        Warn("CONTROL_PERIOD_MISMATCH", "El saldo del cuadro corresponde a otro corte. No se utiliza como saldo histórico del período seleccionado.", hasControl && controlUpdatedAt.HasValue && controlMonth != settings.Month ? 1 : 0);
        Warn("PROJECTION_NOT_RECONCILED", "La facturación mensual aún no está conciliada con los documentos incorporados al cuadro. Actualiza las fuentes antes de usar el cierre proyectado.", hasControl && controlSourcesCurrent && controlMonth == settings.Month && !projectionCovered ? 1 : 0);
        Warn("SALES_MISSING_DATE", "Hay filas sin fecha final ni período de informe conocido. No se les asigna un mes ni se presentan sus totales como completos.", relevant.Count(s => s.Date is null && s.SourceMonth is null));
        Warn("IMPORTED_PERIOD_ADJUSTMENTS", "El total mensual incluye los ajustes del Excel con fecha original distinta o ausente. Se conserva esa fecha en el detalle; no se les inventa un día en el gráfico del mes.", relevant.Count(s => s.SourceMonth is not null && (s.Date is null || Month(s.Date.Value) != settings.Month)));
        Warn("SALES_MISSING_AMOUNT", "Hay filas del alcance sin importe final. El subtotal conocido conserva las demás cifras.", relevant.Count(s => s.Amount is null));
        Warn("EXCLUDED_REMISSIONS", "Las remisiones se excluyen de ventas para evitar sumar entregas y facturación como si fueran ventas diferentes.", effective.Count(e => Remission(e.Sale)));
        Warn("EXCLUDED_CANCELLED_DOCUMENTS", "Los documentos con anulación explícita e importe vacío o cero se conservan en el detalle y se excluyen de ventas. No bloquean el cumplimiento por falta de importe, fecha o línea.", effective.Count(e => e.Sale.CancellationEvidence is not null && (Current(e.Sale) || e.Sale.SourceMonth is null && e.Sale.Date is null)));
        Warn("OUTSIDE_MONTH", "Hay filas con fecha fuera del período. Se conservan en el detalle sin sumarlas a las ventas del mes.", effective.Count(e => !Remission(e.Sale) && e.Sale.Date.HasValue && !Current(e.Sale)));
        Warn("CROSS_REPORT_DUPLICATES", "Las copias idénticas de un documento en varios informes se cuentan una sola vez. El detalle conserva su procedencia.", effective.Sum(e => e.Provenance.Count - 1));
        Warn("DOCUMENT_IDENTITY_INCOMPLETE", "Hay filas sin tipo, número o año documental en varios informes. Se conserva su procedencia, pero no se presume que estén libres de superposición.", relevant.Count(AmbiguousIdentity));
        Warn("SALES_UNASSIGNED_LINE", "Hay filas sin línea comercial asignada.", relevant.Count(s => MissingName(s.Line)));
        Warn("SALES_UNASSIGNED_SELLER", "Hay filas sin asesor asignado.", relevant.Count(s => MissingName(s.Seller)));
        Warn("COMPLIANCE_UNASSIGNED_LINE", "La base de cumplimiento está incompleta porque hay líneas sin asignar y exclusiones configuradas.", excluded.Count > 0 ? relevant.Count(s => MissingName(s.Line)) : 0);
        Warn("GENERAL_TARGET_UNDEFINED", "La meta general no está definida o es cero. El porcentaje de cumplimiento no se calcula.", settings.Target is null or 0 ? 1 : 0);
        Warn("SELLER_TARGET_UNDEFINED", "Hay asesores con ventas y sin una meta aplicable mayor que cero. Su cumplimiento queda sin calcular.", sellers.Count(s => s.Rows > 0 && s.Target is null or 0));
        Warn("PENDING_MISSING", "Hay órdenes sin saldo pendiente calculable. No se convierte su ausencia en cero.", pending.MissingCount);
        Warn("FORECAST_INVALID", "Hay OP sin una previsión conciliada para este mes. El subtotal conserva los planes que sí están respaldados.", forecastOrders.Count(o => !o.ForecastValid));
        Warn("FORECAST_PERIOD_NOT_REPORTED", "Hay OP sin previsión registrada para el mes seleccionado. No se trasladan importes entre meses.", forecastOrders.Count(o => o.Row.Calculated.ForecastCoverage is { } coverage && !coverage.Contains(settings.Month)
            && !o.Row.Forecast.Any(f => f.Month == settings.Month) && !o.Row.Calculated.SourcePlans.Any(p => p.Month == settings.Month)));
        Warn("FORECAST_ESTIMATE", "Las previsiones y el cierre proyectado son estimaciones del Cuadro control de ventas.", hasControl ? 1 : 0);
        return new(settings.Month, settings, sources.OrderBy(s => s.Id).ToArray(), metrics, sellers, lines,
            states, warnings.ToArray(), facts, orders, hasControl, hasControl && controlSourcesCurrent, canProject, controlUpdatedAt)
        {
            Matrix = relevant.GroupBy(s => JsonSerializer.Serialize(new[] { s.Seller.ToUpperInvariant(), s.Line.ToUpperInvariant() }))
                .Select(g => new DashboardMatrixCell(g.First().Seller, g.First().Line, Amount(g, false), Amount(g, true), g.Count()))
                .OrderBy(g => g.Seller, Names).ThenBy(g => g.Line, Names).ToArray()
        };
    }

    // Compare financial document coverage, not file IDs or row layouts. A
    // monthly document may combine several RMFC parts without allocating money
    // to OPs artificially. Both directions must match to avoid adding sales
    // already present in an unreduced pending balance, or mixing partial scopes.
    public static bool ProjectionCovered(DashboardFactRow[] facts, ControlDocument[] documents, string month)
    {
        if (!SalesControlEngine.Month(month)) return false;
        try
        {
            var sales = facts.Select(f => f.Sale).Where(s => !Remission(s) && s.CancellationEvidence is null).ToArray();
            var financial = SalesControlEngine.EffectiveDocuments(documents)
                .Where(d => !SalesControlEngine.Remission(d.Type)).ToArray();
            if (sales.Any(s => s.Date is null) || financial.Any(d => d.Date is null)) return false;
            var monthly = sales.Where(s => Month(s.Date!.Value) == month).ToArray();
            var control = financial.Where(d => Month(d.Date!.Value) == month).ToArray();
            if (monthly.Any(s => !SalesControlEngine.Invoice(s.DocumentType) || Key(s.Number).Length == 0 || s.Amount is null)
                || control.Any(d => !SalesControlEngine.Invoice(d.Type) || Key(d.Number).Length == 0
                    || Key(d.Op).Length == 0 || d.Amount is null)) return false;
            string Identity(string type, string number, DateOnly date) => JsonSerializer.Serialize(new[]
            {
                SalesControlEngine.DocumentType(type), Key(number).ToUpperInvariant(), date.Year.ToString(CultureInfo.InvariantCulture)
            });
            var left = monthly.GroupBy(s => Identity(s.DocumentType, s.Number, s.Date!.Value))
                .ToDictionary(g => g.Key, g => (Amount: g.Sum(s => s.Amount!.Value),
                    Dates: g.Select(s => s.Date!.Value).Distinct().Order().ToArray()));
            var right = control.GroupBy(d => Identity(d.Type, d.Number, d.Date!.Value))
                .ToDictionary(g => g.Key, g => (Amount: g.Sum(d => d.Amount!.Value),
                    Dates: g.Select(d => d.Date!.Value).Distinct().Order().ToArray()));
            return left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var other)
                && pair.Value.Amount == other.Amount && pair.Value.Dates.SequenceEqual(other.Dates));
        }
        catch (ReportValidationException) { return false; }
        catch (OverflowException) { return false; }
    }

    public static bool SourcePlanSalesCurrent(ControlMonthly[] snapshot, DashboardSale[] current, Guid[] selected)
    {
        string Signature(Guid report, string key, string type, string number, DateOnly? date, string client, decimal? amount, bool remission, string[] ops)
            => JsonSerializer.Serialize(new { report, key, Type = SalesControlEngine.DocumentType(type), number, date, client, amount, remission, ops });
        var before = snapshot.Where(r => selected.Contains(r.ReportId)).Select(r => Signature(r.ReportId, r.RowKey, r.Type,
            r.Number, r.Date, r.Client, r.Amount, r.IsRemission, r.Ops)).Order(StringComparer.Ordinal);
        var after = current.Select(r => Signature(r.ReportId, r.RowKey, r.DocumentType, r.Number, r.Date, r.Client, r.Amount,
            r.IsRemission, r.Op.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))).Order(StringComparer.Ordinal);
        return before.SequenceEqual(after, StringComparer.Ordinal);
    }

    public static bool SourcePlanBalancesCovered(ControlRow[] rows, string month)
    {
        var plans = rows.Where(r => r.Status is "Planta" or "Inventario" or "Pendiente de Facturar")
            .Select(r => (Row: r, Plan: r.Calculated.SourcePlans.SingleOrDefault(p => p.Month == month)))
            .Where(r => r.Plan?.Amount is not null).ToArray();
        return plans.Length > 0 && plans.All(r => r.Plan!.Issue is null && r.Plan.Pending == r.Row.Calculated.Pending
            && r.Plan.SourceSha256.Length == 64 && r.Plan.Rows.Length > 0);
    }

    private static DashboardControlRow Forecast(ControlRow row, string month)
    {
        // Source plans are independent snapshots for their labelled month, not
        // cumulative allocations of October and November against the same balance.
        var plan = row.Calculated.SourcePlans.SingleOrDefault(p => p.Month == month);
        if (plan is not null && !row.Forecast.Any(f => f.Month == month))
        {
            var reason = plan.Issue ?? (plan.Pending != row.Calculated.Pending ? "El saldo de la OP cambió respecto a su previsión de origen." : null);
            return new(row, reason is null ? plan.Amount : null, reason is null && plan.Amount.HasValue,
                reason ?? (plan.Amount.HasValue ? "" : "El original no informa una previsión para la OP."));
        }
        string? invalid = null;
        if (row.Calculated.Pending is null) invalid = "La OP no tiene un saldo pendiente conocido.";
        else if (row.Calculated.ForecastCoverage is { } coverage && !coverage.Contains(month)
            && !row.Forecast.Any(f => f.Month == month)) invalid = "La previsión de este mes no está informada en el corte de origen.";
        else if (row.Forecast.Any(f => f is null || !SalesControlEngine.Month(f.Month) || f.Amount < 0)
            || row.Forecast.Select(f => f.Month).Distinct().Count() != row.Forecast.Length)
            invalid = "La OP tiene meses repetidos o previsiones con mes o importe inválido.";
        else if (row.Forecast.Sum(f => f.Amount) > Math.Max(row.Calculated.Pending.Value, 0))
            invalid = "La suma de previsiones de todos los meses supera el saldo pendiente disponible.";
        return new(row, invalid is null ? row.Forecast.Where(f => f.Month == month).Sum(f => f.Amount) : null,
            invalid is null, invalid ?? "");
    }

    private static DashboardAmount Pending(IEnumerable<ControlRow> rows, bool available)
    {
        var values = rows.Select(r => r.Calculated.Pending).ToArray();
        return Aggregate(values.Where(v => v.HasValue).Sum(v => v!.Value), values.Count(v => !v.HasValue), available);
    }
    private static DashboardAmount Aggregate(decimal known, int missing, bool available) =>
        new(available && missing == 0 ? known : null, known, missing, available && missing == 0);
    private static decimal? Compliance(decimal? basis, decimal? target) => basis.HasValue && target is > 0 ? basis / target : null;
    private static bool ValidTarget(decimal? value) => value is null || value >= 0 && value <= MaximumTarget && decimal.Round(value.Value, 2) == value;
    private static bool ValidName(string? value, int length) => !string.IsNullOrWhiteSpace(value)
        && value.Trim().Length <= length && !value.Any(char.IsControl);
    private static string Key(string? value) => value?.Trim() ?? "";
    private static bool MissingName(string value) => string.IsNullOrWhiteSpace(value) || Names.Equals(value, Unassigned);
    private static string Name(string? value) => string.IsNullOrWhiteSpace(value) ? Unassigned : value.Trim();
    private static string Month(DateOnly date) => date.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private static bool Remission(DashboardSale sale) => sale.IsRemission || SalesControlEngine.Remission(sale.DocumentType);
    private static DashboardSale Normalized(DashboardSale row) => row with
    {
        DocumentType = SalesControlEngine.DocumentType(row.DocumentType), Number = Key(row.Number),
        Client = Key(row.Client), Op = Key(row.Op), Line = Name(row.Line), Seller = Name(row.Seller),
        RowKey = Key(row.RowKey), ReportName = Key(row.ReportName)
    };
    private sealed record EffectiveSale(DashboardSale Sale, List<DashboardProvenance> Provenance);
    private static EffectiveSale[] EffectiveSales(DashboardSale[] sales)
    {
        // No invoice-only or amount-only distinct: the entire document multiset
        // must match across reports, including repeated legitimate parts.
        string Signature(DashboardSale sale) => JsonSerializer.Serialize(new[]
        {
            sale.DocumentType, sale.Number.ToUpperInvariant(), sale.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            sale.Client, sale.Op, sale.Line, sale.Seller, sale.Amount?.ToString("G29", CultureInfo.InvariantCulture),
            sale.IsRemission ? "remission" : "sale", sale.CancellationEvidence
        });
        var indexed = sales.Select((s, i) => (Sale: Normalized(s), Index: i)).ToArray();
        string DocumentKey((DashboardSale Sale, int Index) entry)
        {
            var sale = entry.Sale;
            // Without all identity fields, equality cannot prove a cross-report
            // duplicate. Preserve each row and its missing-data warning.
            return sale.DocumentType.Length == 0 || sale.Number.Length == 0 || sale.Date is null
                ? "unidentified:" + entry.Index.ToString(CultureInfo.InvariantCulture)
                : JsonSerializer.Serialize(new[] { sale.DocumentType, sale.Number.ToUpperInvariant(), sale.Date.Value.Year.ToString(CultureInfo.InvariantCulture) });
        }
        var result = new List<EffectiveSale>();
        foreach (var document in indexed.GroupBy(DocumentKey))
        {
            var reports = document.Select(x => x.Sale).GroupBy(s => s.ReportId).OrderBy(g => g.Key).ToArray();
            var expected = reports[0].Select(Signature).Order(StringComparer.Ordinal).ToArray();
            if (reports.Skip(1).Any(report => !report.Select(Signature).Order(StringComparer.Ordinal).SequenceEqual(expected, StringComparer.Ordinal)))
                throw new ReportValidationException($"Los informes seleccionados contienen versiones superpuestas y distintas del documento {reports[0].First().Number}. Selecciona un conjunto sin superponer versiones.");
            var rows = reports[0].OrderBy(s => s.RowKey, StringComparer.Ordinal)
                .Select(s => new EffectiveSale(s, [new(s.ReportId, s.ReportName, s.RowKey)])).ToArray();
            foreach (var report in reports.Skip(1))
            {
                var copies = report.OrderBy(s => s.RowKey, StringComparer.Ordinal).GroupBy(Signature)
                    .ToDictionary(g => g.Key, g => new Queue<DashboardSale>(g), StringComparer.Ordinal);
                foreach (var row in rows)
                {
                    var copy = copies[Signature(row.Sale)].Dequeue();
                    row.Provenance.Add(new(copy.ReportId, copy.ReportName, copy.RowKey));
                }
            }
            result.AddRange(rows);
        }
        return result.OrderBy(r => r.Sale.Date).ThenBy(r => r.Sale.Number, StringComparer.Ordinal)
            .ThenBy(r => r.Sale.ReportId).ThenBy(r => r.Sale.RowKey, StringComparer.Ordinal).ToArray();
    }
}
