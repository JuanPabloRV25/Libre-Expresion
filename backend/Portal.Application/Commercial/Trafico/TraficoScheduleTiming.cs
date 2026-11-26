namespace Portal.Application.Commercial.Trafico;

// Q:T of the reference workbook. Kept separate from the dashboard's current-run
// timing: the workbook freezes at the FIRST terminal event, even after reopening,
// and its warning threshold includes today (unlike RemainingBusinessDays).
public sealed record TraficoScheduleTiming(DateOnly AsOf, DateOnly? FirstClosedOn,
    int? TransitBusinessDays, int? AgreedBusinessDays, string State, string Message)
{
    public static TraficoScheduleTiming Calculate(DateOnly ingress, DateOnly? agreed, string currentStatus,
        DateOnly today, DateOnly? firstClosedOn = null, bool hasDelivered = false, bool hasCancelled = false)
    {
        TraficoScheduleTiming Result(string state, string message, int? transit = null, int? planned = null)
            => new(today, firstClosedOn, transit, planned, state, message);
        if (ingress > today || agreed < ingress || firstClosedOn < ingress || firstClosedOn > today)
            return Result("invalidDates", "Revisar fechas");
        var missingClosure = firstClosedOn is null && currentStatus is "ENTREGADO" or "ANULADA";
        var transit = missingClosure ? (int?)null : ColombiaBusinessCalendar.Count(ingress, firstClosedOn ?? today);
        var planned = agreed.HasValue ? ColombiaBusinessCalendar.Count(ingress, agreed.Value) : (int?)null;
        if (!hasDelivered && (hasCancelled || currentStatus == "ANULADA")) return Result("cancelled", "Anulada", transit, planned);
        if (!agreed.HasValue) return Result("missingAgreement", "Sin fecha acordada", transit);
        if (hasDelivered || currentStatus == "ENTREGADO")
        {
            if (!transit.HasValue) return Result("missingClosure", "Entrega sin cierre registrado", null, planned);
            return Result(transit <= planned ? "deliveredOnTime" : "deliveredLate",
                transit <= planned ? "Entregada a tiempo" : "Entregada tarde", transit, planned);
        }
        if (today > agreed.Value) return Result("overdue", "Vencida", transit, planned);
        var inclusiveRemaining = ColombiaBusinessCalendar.Count(today, agreed.Value) + (ColombiaBusinessCalendar.IsBusinessDay(today) ? 1 : 0);
        return Result(inclusiveRemaining <= 2 ? "dueSoon" : "onTrack", inclusiveRemaining <= 2 ? "Por vencer" : "En curso", transit, planned);
    }
}
