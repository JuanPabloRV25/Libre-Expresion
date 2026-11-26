using System.Globalization;
using System.Text.RegularExpressions;
using Portal.Application.Commercial.ProductionOrders;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Portal.Infrastructure.Commercial.ProductionOrders;

public sealed partial class EmlazeQuotationImporter
{
    private sealed record PdfQuote(IReadOnlyList<string> Lines, IReadOnlyList<PdfItem> Items);
    private sealed record PdfTable(double ItemLeft, double ItemRight, double QuantityLeft);

    private sealed class PdfItem(int number)
    {
        public int Number { get; } = number;
        public List<string> Descriptions { get; } = [];
        public List<QuotationPriceOptionDto> Options { get; } = [];
        public bool HasUnreadablePrice { get; set; }
    }

    private static PdfQuote ReadPdf(byte[] bytes)
    {
        using var document = PdfDocument.Open(bytes);
        var lines = new List<string>();
        var items = new List<PdfItem>();
        PdfTable? table = null;
        PdfItem? current = null;

        foreach (var page in document.GetPages())
        {
            var words = page.GetWords().ToArray();
            // Preserve the established reading order for metadata and legacy layouts.
            lines.AddRange(words.GroupBy(word => Math.Round(word.BoundingBox.Bottom / 2d) * 2d)
                .OrderByDescending(row => row.Key)
                .Select(row => JoinWords(row.OrderBy(word => word.BoundingBox.Left))));

            var rows = AlignRows(words);
            var header = rows.FindIndex(row => PdfTableHeaderRegex().IsMatch(JoinWords(row)));
            if (header >= 0)
            {
                var columns = rows[header];
                var item = columns[0].BoundingBox;
                var quantity = columns.First(word => word.Text.Equals("Cantidad", StringComparison.OrdinalIgnoreCase));
                var options = columns.FirstOrDefault(word => word.Text.StartsWith("Opc", StringComparison.OrdinalIgnoreCase));
                table = new PdfTable(item.Left - 3, item.Right + 3, (options ?? quantity).BoundingBox.Left - 8);
            }
            if (table is null) continue;

            foreach (var row in rows.Skip(header + 1))
            {
                if (PdfTableFooterRegex().IsMatch(JoinWords(row)))
                {
                    table = null;
                    current = null;
                    break;
                }

                var first = row[0];
                var number = ItemNumber(first, table);
                var isItem = number > 0;
                if (isItem)
                {
                    current = new PdfItem(number);
                    items.Add(current);
                }
                if (current is null) continue;

                var content = isItem ? row[1..] : row;
                ReadPdfItemRow(content, table.QuantityLeft, current);
            }
        }
        return new PdfQuote(lines, items);
    }

    private static int ItemNumber(Word word, PdfTable table) =>
        word.BoundingBox.Left >= table.ItemLeft && word.BoundingBox.Right <= table.ItemRight
            && int.TryParse(word.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

    // Use the text baseline, which is independent of the height of individual
    // glyphs, and allow the small offset between Emlaze's text and price cells.
    private static List<Word[]> AlignRows(IEnumerable<Word> words)
    {
        const double tolerance = 2.0;
        var rows = new List<Word[]>();
        var current = new List<Word>();
        var anchor = double.PositiveInfinity;
        foreach (var word in words.OrderByDescending(Baseline))
        {
            var y = Baseline(word);
            if (current.Count == 0 || anchor - y > tolerance)
            {
                if (current.Count > 0) rows.Add(current.OrderBy(word => word.BoundingBox.Left).ToArray());
                current.Clear();
                anchor = y;
            }
            current.Add(word);
        }
        if (current.Count > 0) rows.Add(current.OrderBy(word => word.BoundingBox.Left).ToArray());
        return rows;
    }

    private static double Baseline(Word word) => word.Letters[0].StartBaseLine.Y;

    private static void ReadPdfItemRow(Word[] row, double quantityLeft, PdfItem item)
    {
        var start = Array.FindIndex(row, word => word.BoundingBox.Left >= quantityLeft);
        if (start < 0)
        {
            if (row.Length > 0) item.Descriptions.Add(JoinWords(row));
            return;
        }

        var tail = JoinWords(row.Skip(start));
        var match = PdfPriceRegex().Match(tail);
        if (match.Success)
        {
            var quantity = ParseNumber(match.Groups["quantity"].Value);
            var unit = ParseNumber(match.Groups["unit"].Value);
            var net = ParseNumber(match.Groups["net"].Value);
            if (quantity > 0 && unit > 0 && net > 0)
            {
                item.Options.Add(new(quantity, unit, net));
                var description = Clean($"{JoinWords(row.Take(start))} {tail[..match.Index]}");
                if (description.Length > 0) item.Descriptions.Add(description);
                return;
            }
        }

        // A monetary cell in the price area with no reliable association needs
        // review. Keep the description and avoid borrowing a price from another item.
        if (tail.Contains('$'))
        {
            item.HasUnreadablePrice = true;
            if (start > 0) item.Descriptions.Add(JoinWords(row.Take(start)));
        }
        else if (row.Length > 0)
        {
            item.Descriptions.Add(JoinWords(row));
        }
    }

    private static List<QuotationItemDto> ParsePdfItems(IReadOnlyList<PdfItem> source, List<string> warnings)
    {
        var items = new List<QuotationItemDto>();
        foreach (var item in source)
        {
            var description = Clean(string.Join(" ", item.Descriptions));
            if (description.Length == 0 || item.Options.Count == 0)
            {
                warnings.Add($"No se pudo asociar la descripción, la cantidad y el precio del ítem {item.Number}. Revisa ese ítem en el PDF.");
                continue;
            }
            if (item.HasUnreadablePrice)
                warnings.Add($"Falta verificar una opción de cantidad y precio del ítem {item.Number}. Consulta el PDF antes de guardar.");
            if (BreakdownRegex().IsMatch(description))
                warnings.Add($"El ítem {item.Number} detalla varias referencias en la descripción. La cantidad y el precio de la tabla corresponden al conjunto.");

            var options = item.Options.Distinct().ToArray();
            var previewItem = ItemStartRegex().IsMatch(description)
                ? CreateItem(items.Count, description, options)
                : CreateGeneralPdfItem(items.Count, item.Descriptions, description, options);
            items.Add(previewItem);
        }
        return items;
    }

    private static QuotationItemDto CreateGeneralPdfItem(int index, IEnumerable<string> lines, string description,
        IReadOnlyList<QuotationPriceOptionDto> options)
    {
        var material = lines.Select(line => Capture(line,
            @"\bMATERIAL\s*:\s*(.+?)(?=\s+-(?:\s+|$)|\s+CAL(?:IBRE)?\.?\s*:?\s*\d|$)")).FirstOrDefault(value => value is not null);
        var openSize = lines.Select(line => Capture(line,
            @"\b(?:MEDIDA|TAMAÑO)\s+ABIERT[AO]\s*:\s*(.+?)(?=\s+-(?:\s+|$)|$)")).FirstOrDefault(value => value is not null);
        var caliber = Capture(description, @"\bCAL(?:IBRE)?\.?\s*:?\s*(\d+(?:[.,]\d+)?)(?![\p{L}\d])");
        const string inksLabel = @"\b(?:IMPRESI[OÓ]N|TINTAS)\s*:\s*";
        const string inkCount = @"\d+\s*X\s*\d+";
        var inks = Capture(description, inksLabel + "(" + inkCount + ")");
        var process = Capture(description, inksLabel + inkCount + @"\s*\(([^)]+)\)");
        return new(index, description, ProductName(description), openSize, material, caliber, inks, process, options);
    }

    private static void WarnAboutReferenceCount(string[] lines, int itemCount, List<string> warnings)
    {
        var reference = lines.FirstOrDefault(line => line.StartsWith("Referencia:", StringComparison.OrdinalIgnoreCase));
        if (reference is null) return;
        var count = ReferenceCountRegex().Match(reference);
        if (count.Success && int.TryParse(count.Groups["count"].Value, out var declared) && declared > itemCount)
            warnings.Add($"La cotización indica {declared} referencias y la tabla muestra {itemCount} con precio. Verifica el desglose en el PDF.");
    }

    private static string JoinWords(IEnumerable<Word> words) => string.Join(" ", words.Select(word => word.Text));

    private const string PdfNumber = @"(?:\d{1,3}(?:\.\d{3})+|\d+)(?:,\d+)?";

    [GeneratedRegex(@"^Items?\s+Descripci[oó]n\s+(?:Opc\.?\s+)?Cantidad\s+Vr[_\s]Unidad\s+Vr[_\s]Neto\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PdfTableHeaderRegex();

    [GeneratedRegex(@"^(?:Condiciones comerciales|Observaciones Generales|Subtotal\s*:|Total\s*:)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PdfTableFooterRegex();

    [GeneratedRegex(@"(?<![\d.,])(?<quantity>" + PdfNumber + @")\s+\$\s*(?<unit>" + PdfNumber + @")\s+\$\s*(?<net>" + PdfNumber + @")(?:\s+\$\s*" + PdfNumber + @"){0,2}\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PdfPriceRegex();

    [GeneratedRegex(@"\bREF(?:ERENCIAS)?\.?\s+Y\s+CANTIDADES\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BreakdownRegex();

    [GeneratedRegex(@"\b(?<count>\d+)\s+REF(?:ERENCIAS)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceCountRegex();
}
