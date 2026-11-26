using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Portal.Application.Commercial.SalesDashboard;

public static class DashboardCancellation
{
    private static string Text(string value) => Regex.Replace(string.Concat(value.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToUpperInvariant(), @"\s+", " ").Trim();

    // Only explicit cancellation evidence in an empty/zero-value source row.
    // Never infer cancellation from NA, missing dates/amounts or customer names
    // containing the word. A narrative must affirm cancellation of THIS invoice.
    public static string? Evidence(string type, string number, string client, IEnumerable<string> details, decimal? amount)
    {
        if (amount is not (null or 0)) return null;
        if (Text(client) is "ANULADA" or "ANULADO") return "Cliente: " + client.Trim();
        var detail = details.FirstOrDefault(d => Text(d) is "ANULADA" or "ANULADO");
        if (detail is not null) return "Detalle: " + detail.Trim();
        if (Regex.IsMatch(Text(number), @"^[A-Z0-9-]+ \(?ANULAD[AO]\)?$", RegexOptions.CultureInvariant))
            return "Número de documento: " + number.Trim();
        var doc = Text(type); var id = Text(number); var note = Text(client);
        if (doc.Length == 0 || id.Length == 0 || note.Contains("NO SE ANULO", StringComparison.Ordinal)) return null;
        var match = Regex.Match(note, @"\bQUE SE ANULO (?:LA |EL )?" + Regex.Escape(doc) + " " + Regex.Escape(id) + @"\b", RegexOptions.CultureInvariant);
        return match.Success ? "Nota del cliente: " + match.Value : null;
    }
}
