using Portal.Application.Commercial.Trafico;

namespace Portal.Application.Commercial.SalesDashboard;

public static class SalesDashboardResults
{
    public static DashboardDay[] Daily(DashboardFactRow[] facts) => facts.Where(f => f.Included && f.Sale.Date.HasValue)
        .GroupBy(f => f.Sale.Date!.Value).OrderBy(g => g.Key).Select(g =>
        {
            var missing = g.Count(f => !f.Sale.Amount.HasValue);
            var known = g.Sum(f => f.Sale.Amount ?? 0);
            return new DashboardDay(g.Key, new(missing == 0 ? known : null, known, missing, missing == 0));
        }).ToArray();

    public static DashboardTraffic Traffic(TraficoDeliveryResult[] rows, DateOnly asOf)
    {
        if (rows.Any(r => r.Timing.AsOf != asOf))
            throw new Portal.Application.Commercial.Reports.ReportValidationException("Cambió el día de consulta. Actualiza el dashboard para mantener el mismo corte.", 409);
        bool Active(TraficoDeliveryResult row) => row.Status is not ("ENTREGADO" or "ANULADA" or "POR CONFIRMAR");
        var unconfirmed = rows.Count(r => r.Status == "POR CONFIRMAR");
        var delivered = rows.Count(r => r.Status == "ENTREGADO");
        var cancelled = rows.Count(r => r.Status == "ANULADA");
        var active = rows.Where(Active).ToArray();
        var overdue = active.Count(r => r.Timing.State == "overdue");
        var missing = active.Count(r => r.Timing.State == "missingDelivery");
        var invalid = active.Count(r => r.Timing.State == "invalidDates");
        var within = active.Length - overdue - missing - invalid;
        return new(asOf, rows.Length, delivered, cancelled, active.Length, overdue,
            active.Count(r => r.Timing.State is "dueSoon" or "dueToday"), missing, invalid,
            [new("delivered", "Entregadas", delivered), new("within", "Activas en plazo", within),
             new("overdue", "Activas vencidas", overdue), new("missing", "Sin fecha de entrega", missing),
             new("invalid", "Fechas por revisar", invalid), new("cancelled", "Anuladas", cancelled), new("unconfirmed", "Sin equivalencia confirmada", unconfirmed)],
            active.Where(r => r.Timing.State is "overdue" or "dueSoon" or "dueToday")
                .OrderByDescending(r => r.Timing.State == "overdue").ThenByDescending(r => r.Timing.OverdueBusinessDays)
                .ThenBy(r => r.Delivery).ThenBy(r => r.Op, StringComparer.Ordinal).Take(5).ToArray());
    }
}
