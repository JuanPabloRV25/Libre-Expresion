using System.Text.RegularExpressions;

namespace Portal.Infrastructure.Commercial.ProductionOrders;

internal static partial class ProductionOrderTaxId
{
    private const string Nit = @"(?:[0-9]{1,3}(?:\.[0-9]{3}){1,4}|[0-9]{1,15})(?:\s*[-–]\s*[0-9])?";

    internal static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var candidate = value.Trim();
        return NitOnly().IsMatch(candidate)
            ? Regex.Replace(candidate, @"[.\s]", "").Replace('–', '-')
            : null;
    }

    internal static string? ReadQuotationClient(IReadOnlyList<string> lines, int attentionIndex)
    {
        if (attentionIndex < 1) return null;
        var matches = lines.Skip(attentionIndex + 1)
            .TakeWhile(line => !EndOfCustomerHeader().IsMatch(line))
            .Select(line => QuotationNitLine().Match(line))
            .Where(match => match.Success)
            .Select(match => Normalize(match.Groups["nit"].Value))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal static string? Display(string? clientName, string? clientNit)
    {
        if (string.IsNullOrWhiteSpace(clientNit)) return clientName;
        var name = TrailingNit().Replace(clientName ?? "", "").TrimEnd();
        return string.IsNullOrWhiteSpace(name) ? $"NIT {clientNit}" : $"{name} NIT {clientNit}";
    }

    [GeneratedRegex("^" + Nit + "$", RegexOptions.CultureInvariant)]
    private static partial Regex NitOnly();

    [GeneratedRegex(@"^NIT(?:\s+(?:DEL\s+)?CLIENTE)?\s*:?\s*(?<nit>" + Nit + @")(?=\s*(?:$|VALIDEZ\s*:))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuotationNitLine();

    [GeneratedRegex(@"^(?:[ÍI]TEMS?\b|DESCRIPCI[ÓO]N\b|CONDICIONES\b|OBSERVACIONES\b|COTIZACI[ÓO]N\b|NIT\s+(?:DEL\s+)?(?:EMISOR|PROVEEDOR)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndOfCustomerHeader();

    [GeneratedRegex(@"\s+NIT\s*:?\s*" + Nit + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingNit();
}
