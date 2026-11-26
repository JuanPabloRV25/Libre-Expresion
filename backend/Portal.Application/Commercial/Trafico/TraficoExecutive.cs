namespace Portal.Application.Commercial.Trafico;

public static class TraficoExecutive
{
    public static string Code(string? value) => (value ?? "").Trim().ToUpperInvariant();
    public static string Name(string? value)
    {
        var text = string.Join(" ", (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var key = text.ToUpperInvariant();
        return key is "REVISE CODIGO" or "REVISE CÓDIGO" or "VER PARTIDAS" or "—" or "-"
            || key.StartsWith('#') || !text.Any(char.IsLetter) ? "" : text;
    }

    public static string Resolve(IEnumerable<TraficoSourceRow[]> groups, IReadOnlyDictionary<string, string> users,
        IReadOnlyDictionary<string, string> catalog)
    {
        foreach (var group in groups)
        {
            var names = group.Select(row =>
            {
                var code = Code(row.AdvisorCode);
                if (code.Length == 0)
                    code = Code(row.Original.GetValueOrDefault("CODVENDEDOR") ?? row.Original.GetValueOrDefault("CODIGOVENDEDOR"));
                if (code.Length > 0 && users.TryGetValue(code, out var user)) return Name(user);
                if (code.Length > 0 && catalog.TryGetValue(code, out var seller)) return Name(seller);
                return Name(row.Executive);
            }).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (names.Length > 1) return "";
            if (names.Length == 1) return names[0];
        }
        return "";
    }
}
