using System.Globalization;

namespace Portal.Application.Commercial.Reports;

/// <summary>A manually declared row in the same ten-column monthly sales result.</summary>
public static class ReportRemissionPolicy
{
    public static SalesGroup Create(AddRemissionRequest request, string key)
    {
        string Required(string? value, string field) => !string.IsNullOrWhiteSpace(value)
            ? value.Trim() : throw new ReportValidationException($"Completa {field} para guardar la remisión.");
        var row = new SalesGroup(key, key, Required(request.Number, "NUMERO"), Required(request.Date, "FECHA"),
            Required(request.Op, "NUMERO OP"), "", Required(request.Client, "NOMBRE"), Required(request.Term, "PLAZO"),
            request.Amount, Required(request.Factura, "FACTURA"), Required(request.Line, "LINEA"),
            Required(request.Seller, "VENDEDOR"), [Required(request.Detail, "DETALLE")], [], [], true)
        { IsRemission = true, AmountMode = "remission", OpCount = ReportAmountPolicy.Numbers(request.Op).Length };
        Validate(row);
        return row;
    }

    public static void Validate(SalesGroup row)
    {
        var fields = new (string Field, string Value)[]
        {
            ("NUMERO OP", row.Op), ("FACTURA", row.Factura), ("NUMERO", row.Number), ("FECHA", row.Date),
            ("NOMBRE", row.Client), ("PLAZO", row.Term), ("DETALLE", string.Join("\n", row.Details)),
            ("LINEA", row.Line), ("VENDEDOR", row.Seller)
        };
        foreach (var (field, value) in fields)
            if (string.IsNullOrWhiteSpace(value)) throw new ReportValidationException($"Completa {field} para guardar la remisión.");
        if (!DateOnly.TryParseExact(row.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new ReportValidationException("FECHA debe ser una fecha válida para guardar la remisión.");
        if (!row.Amount.HasValue) throw new ReportValidationException("Completa VALOR_BRUT para guardar la remisión.");
        if (row.Amount.Value is < -999999999999m or > 999999999999m || decimal.Round(row.Amount.Value, 2) != row.Amount.Value)
            throw new ReportValidationException("El importe debe tener como máximo dos decimales y estar dentro del tamaño permitido.");
        ReportPreparationEngine.ValidateRow(row);
    }

    public static SalesGroup Apply(SalesGroup row, PreparedRowEdit edit)
    {
        if (edit.Restore || edit.HistoryIds is not null || edit.HistoryReferenceId.HasValue)
            throw new ReportValidationException("La remisión se edita con sus diez campos manuales.");
        var next = row with
        {
            Op = edit.Op?.Trim() ?? row.Op, Factura = edit.Factura?.Trim() ?? row.Factura,
            Number = edit.Number?.Trim() ?? row.Number, Date = edit.Date?.Trim() ?? row.Date,
            Client = edit.Client?.Trim() ?? row.Client, Term = edit.Term?.Trim() ?? row.Term,
            Amount = edit.SetAmount ? edit.Amount : row.Amount,
            Details = edit.Detail is null ? row.Details : [edit.Detail.Trim()],
            Line = edit.Line?.Trim() ?? row.Line, Seller = edit.Seller?.Trim() ?? row.Seller, Modified = true
        };
        Validate(next);
        return next with { AmountMode = "remission", OpCount = ReportAmountPolicy.Numbers(next.Op).Length };
    }
}
