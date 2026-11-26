namespace Portal.Application.Commercial.Trafico;

public sealed record TraficoDeliveryTiming(DateOnly AsOf, DateOnly? ClosedOn, int? PlannedBusinessDays,
    int? ElapsedBusinessDays, int? RemainingBusinessDays, int? OverdueBusinessDays, string State, string Message)
{
    public static TraficoDeliveryTiming Calculate(DateOnly ingress, DateOnly? delivery, string status, DateOnly today, DateOnly? closedOn = null)
    {
        var closed = status is "ENTREGADO" or "ANULADA";
        if (!closed) closedOn = null;
        TraficoDeliveryTiming Result(string state, string message, int? planned = null, int? elapsed = null, int? remaining = null, int? overdue = null)
            => new(today, closedOn, planned, elapsed, remaining, overdue, state, message);
        if (ingress > today || delivery < ingress || closedOn < ingress || closedOn > today)
            return Result("invalidDates", "Revisar fechas del seguimiento");
        if (status == "POR CONFIRMAR") return Result("unconfirmed", "Estado del informe pendiente de confirmar");

        var planned = delivery.HasValue ? ColombiaBusinessCalendar.Count(ingress, delivery.Value) : (int?)null;
        var end = closed ? closedOn : today;
        var elapsed = end.HasValue ? ColombiaBusinessCalendar.Count(ingress, end.Value) : (int?)null;
        if (status == "ANULADA") return Result("cancelled", "Anulada", planned, elapsed);
        if (closed && !closedOn.HasValue)
            return Result("delivered", "Entregada · sin fecha de cierre registrada", planned);
        if (!delivery.HasValue)
            return Result("missingDelivery", closed ? "Entregada · sin fecha de entrega acordada" : "Sin fecha de entrega", elapsed: elapsed);

        var overdue = end!.Value > delivery.Value ? ColombiaBusinessCalendar.Count(delivery.Value, end.Value) : 0;
        if (closed)
            return Result(overdue > 0 ? "deliveredLate" : "deliveredOnTime",
                overdue > 0 ? $"Entregada · {Days(overdue)} de retraso" : "Entregada a tiempo", planned, elapsed, overdue: overdue);
        var remaining = delivery.Value > today ? ColombiaBusinessCalendar.Count(today, delivery.Value) : 0;
        if (today > delivery.Value)
            return Result("overdue", $"Vencida · {Days(overdue)} de retraso", planned, elapsed, 0, overdue);
        if (today == delivery.Value)
            return Result("dueToday", "Entrega hoy", planned, elapsed, 0, 0);
        return Result(remaining <= 2 ? "dueSoon" : "onTrack", $"{(remaining == 1 ? "Falta" : "Faltan")} {Days(remaining)}", planned, elapsed, remaining, 0);
    }

    private static string Days(int days) => days == 1 ? "1 día hábil" : $"{days} días hábiles";
}
