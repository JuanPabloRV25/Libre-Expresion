using System.Text.Json;
using Portal.Application.Commercial.Reports;

namespace Portal.Application.Commercial.Trafico;

public static class TraficoManualValues
{
    public static readonly string[] EditableFields = ["client", "reference", "productCode", "executive", "delivery", "quantity", "unitPrice", "orderValue", "agreedDelivery"];
    public static readonly TraficoValues EmptyValues = new("", "", "", "", null, null, null, null, null);
    public static TraficoValueEdits Read(string json)
    {
        var value = JsonSerializer.Deserialize<TraficoValueEdits>(json, TraficoEngine.Json);
        return value is { Fields: not null, Values: not null } ? value : new([], EmptyValues);
    }
    public static void Validate(TraficoValueEdits edits)
    {
        if (edits.Fields is null || edits.Values is null || edits.Fields.Length > EditableFields.Length
            || edits.Fields.Distinct().Count() != edits.Fields.Length || edits.Fields.Any(field => !EditableFields.Contains(field)))
            throw new ReportValidationException("Selecciona campos válidos de Tráfico. La OP no se puede editar.");
        var v = edits.Values;
        foreach (var (field, text) in new[] { ("client", v.Client), ("reference", v.Reference), ("productCode", v.ProductCode), ("executive", v.Executive) })
            if (edits.Fields.Contains(field) && (text is null || text.Length > 1000 || text.Any(c => char.IsControl(c) && c is not '\n' and not '\r' and not '\t')))
                throw new ReportValidationException("Revisa los textos de Tráfico: máximo 1.000 caracteres por campo.");
        if (edits.Fields.Contains("delivery") && v.Delivery is { Year: < 2000 or > 2100 })
            throw new ReportValidationException("Revisa la fecha de entrega.");
        if (edits.Fields.Contains("agreedDelivery") && v.AgreedDelivery is { Year: < 2000 or > 2100 })
            throw new ReportValidationException("Revisa la nueva fecha acordada.");
        foreach (var (field, number) in new[] { ("quantity", v.Quantity), ("unitPrice", v.UnitPrice), ("orderValue", v.OrderValue) })
            if (edits.Fields.Contains(field) && number.HasValue && (number.Value is < -9007199254740991m or > 9007199254740991m || decimal.Round(number.Value, 8) != number.Value))
                throw new ReportValidationException("Revisa cantidades y valores: máximo ocho decimales y un número representable en el formulario.");
    }
    private static TraficoValues Copy(TraficoValues source, TraficoValueEdits edits)
    {
        var f = edits.Fields;var v = edits.Values;
        return source with { Client = f.Contains("client") ? v.Client : source.Client,
            Reference = f.Contains("reference") ? v.Reference : source.Reference,
            ProductCode = f.Contains("productCode") ? v.ProductCode : source.ProductCode,
            Executive = f.Contains("executive") ? v.Executive : source.Executive,
            Delivery = f.Contains("delivery") ? v.Delivery : source.Delivery,
            AgreedDelivery = f.Contains("agreedDelivery") ? v.AgreedDelivery : source.AgreedDelivery,
            Quantity = f.Contains("quantity") ? v.Quantity : source.Quantity,
            UnitPrice = f.Contains("unitPrice") ? v.UnitPrice : source.UnitPrice,
            OrderValue = f.Contains("orderValue") ? v.OrderValue : source.OrderValue };
    }
    public static TraficoValueEdits Merge(TraficoValueEdits current, TraficoValueEdits? edits, bool restore)
    {
        if (restore) current = new([], EmptyValues) { SourceDelivery = current.SourceDelivery, SourceDeliveryOrigin = current.SourceDeliveryOrigin };
        if (edits is null) return current;
        Validate(edits);
        return new(current.Fields.Concat(edits.Fields).Distinct().ToArray(), Copy(current.Values, edits))
            { SourceDelivery = current.SourceDelivery, SourceDeliveryOrigin = current.SourceDeliveryOrigin };
    }
    public static TraficoValues Resolve(TraficoValues source, TraficoValueEdits manual)
    {
        var result = Copy(source, manual);
        if (!manual.Fields.Contains("agreedDelivery")) result = result with { AgreedDelivery = result.Delivery };
        if (!manual.Fields.Contains("orderValue") && (manual.Fields.Contains("quantity") || manual.Fields.Contains("unitPrice")))
        {
            try { result = result with { OrderValue = result.Quantity.HasValue && result.UnitPrice.HasValue
                ? decimal.Round(checked(result.Quantity.Value * result.UnitPrice.Value), 8, MidpointRounding.AwayFromZero) : null }; }
            catch (OverflowException) { throw new ReportValidationException("La cantidad y el valor unitario producen un importe demasiado grande."); }
        }
        return result;
    }
}
