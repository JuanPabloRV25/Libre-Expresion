using System.Text.RegularExpressions;

namespace Portal.Application.Commercial.Rmfc;

public static class RmfcIdentifiers
{
    // Identifiers stay text: do not round long numbers or erase leading zeros.
    public static string DocumentNumber(string? value)
    {
        var text = value?.Trim() ?? "";
        foreach (var separator in new[] { ".", ",", " ", "\u00a0", "\u202f" })
            if (Regex.IsMatch(text, "^[0-9]{1,3}(?:" + Regex.Escape(separator) + "[0-9]{3})+$", RegexOptions.CultureInvariant))
                return text.Replace(separator, "", StringComparison.Ordinal);
        return text;
    }
}
