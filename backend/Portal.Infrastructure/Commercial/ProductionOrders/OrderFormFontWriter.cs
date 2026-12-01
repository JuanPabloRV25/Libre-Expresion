using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.TrueType;
using UglyToad.PdfPig.Fonts.TrueType.Parser;
using UglyToad.PdfPig.Graphics.Operations.TextShowing;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace Portal.Infrastructure.Commercial.ProductionOrders;

internal sealed class OrderFormFontWriter : ITokenWriter
{
    private static readonly Lazy<FontProgram> Regular = new(() => new("Portal.OrderFont", "Carlito-Regular",
        [-489.26m, -258.30m, 1147.95m, 1014.65m], 641.60m, 212.84m));
    private static readonly Lazy<FontProgram> Bold = new(() => new("Portal.OrderFontBold", "Carlito-Bold",
        [-501.46m, -272.46m, 1164.55m, 1019.53m], 648.44m, 216.58m));

    private readonly FontUse regular = new(Regular.Value);
    private readonly FontUse bold = new(Bold.Value);
    private readonly List<(ObjectToken Token, FontUse Use)> fontSlots = [];

    internal static byte[] FontBytes(bool heavy) => (heavy ? Bold.Value : Regular.Value).Bytes;

    internal static double LabelWidth(string text, bool heavy)
    {
        var font = (heavy ? Bold.Value : Regular.Value).Font;
        var advance = 0d;
        foreach (var character in text.EnumerateRunes())
            if (font.TryGetAdvanceWidth(character.Value, out var width)) advance += width;
        return advance / font.GetUnitsPerEm();
    }

    internal void AddText(PdfPageBuilder page, string text, decimal size, PdfPoint position,
        PdfDocumentBuilder.AddedFont slot, bool heavy)
    {
        if (text.Length == 0) return;
        // PdfPig sets up the font resource and text geometry. Only the text operand
        // is replaced here. The font resource is written as a composite font below.
        page.AddText("A", size, position, slot);
        var operations = page.CurrentStream.Operations;
        if (operations[^2] is not ShowText)
            throw new InvalidOperationException("Unexpected FO-011 PDF text operator.");
        operations[^2] = new ShowText((heavy ? bold : regular).Encode(text));
    }

    public void WriteToken(IToken token, Stream output)
    {
        if (token is ObjectToken { Data: DictionaryToken dictionary } obj
            && dictionary.TryGet(NameToken.Subtype, out var subtype) && subtype.Equals(NameToken.Type1)
            && dictionary.TryGet(NameToken.BaseFont, out var name) && name is NameToken fontName)
        {
            var use = fontName.Data switch
            {
                "Helvetica" => regular,
                "Helvetica-Bold" => bold,
                _ => throw new InvalidOperationException("Unexpected FO-011 PDF font slot.")
            };
            fontSlots.Add((obj, use));
            return;
        }

        TokenWriter.Instance.WriteToken(token, output);
    }

    public void WriteObject(long number, int generation, byte[] data, Stream output) =>
        TokenWriter.Instance.WriteObject(number, generation, data, output);

    public void WriteCrossReferenceTable(IReadOnlyDictionary<IndirectReference, long> offsets,
        IndirectReference root, Stream output, IndirectReference? information)
    {
        if (fontSlots.Count != 2 || fontSlots.Select(slot => slot.Use).Distinct().Count() != 2)
            throw new InvalidOperationException("FO-011 PDF font slots are missing.");

        var positions = new Dictionary<IndirectReference, long>(offsets);
        var next = positions.Keys.Max(reference => reference.ObjectNumber) + 1;
        foreach (var (slot, font) in fontSlots)
        {
            void Write(IndirectReference reference, IToken token)
            {
                positions[reference] = output.Position;
                TokenWriter.Instance.WriteToken(new ObjectToken(slot.Position, reference, token), output);
            }

            IndirectReferenceToken Add(IToken token)
            {
                var reference = new IndirectReference(next++, 0);
                Write(reference, token);
                return new IndirectReferenceToken(reference);
            }

            var program = font.Program;
            var cidToGid = Add(Compress(font.Glyphs()));
            var toUnicode = Add(Compress(font.ToUnicode()));
            var descriptor = Add(Dict(
                ("Type", NameToken.Create("FontDescriptor")), ("FontName", program.Name),
                ("Flags", new NumericToken(32)), ("FontBBox", new ArrayToken(program.Bounds.Select(n => new NumericToken(n)).ToArray())),
                ("Ascent", new NumericToken(952.15m)), ("Descent", new NumericToken(-268.55m)),
                ("CapHeight", new NumericToken(program.CapHeight)), ("StemV", new NumericToken(program.StemV)),
                ("ItalicAngle", new NumericToken(0)), ("FontFile2", Add(program.Embedded))));
            var descendant = Add(Dict(
                ("Type", NameToken.Font), ("Subtype", NameToken.Create("CIDFontType2")), ("BaseFont", program.Name),
                ("CIDSystemInfo", Dict(("Registry", new StringToken("Adobe")), ("Ordering", new StringToken("Identity")),
                    ("Supplement", new NumericToken(0)))),
                ("FontDescriptor", descriptor), ("CIDToGIDMap", cidToGid),
                ("W", new ArrayToken(new IToken[] { new NumericToken(1), new ArrayToken(font.Widths()) }))));
            Write(slot.Number, Dict(
                ("Type", NameToken.Font), ("Subtype", NameToken.Create("Type0")), ("BaseFont", program.Name),
                ("Encoding", NameToken.Create("Identity-H")), ("ToUnicode", toUnicode),
                ("DescendantFonts", new ArrayToken(new IToken[] { descendant }))));
        }

        TokenWriter.Instance.WriteCrossReferenceTable(positions, root, output, information);
    }

    private static DictionaryToken Dict(params (string Key, IToken Value)[] entries) =>
        new(entries.ToDictionary(entry => NameToken.Create(entry.Key), entry => entry.Value));

    private static StreamToken Compress(byte[] bytes, bool embeddedFont = false)
    {
        using var compressed = new MemoryStream();
        using (var deflater = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) deflater.Write(bytes);
        var data = compressed.ToArray();
        var dictionary = Dict(("Length", new NumericToken(data.Length)), ("Filter", NameToken.FlateDecode));
        if (embeddedFont) dictionary = dictionary.With(NameToken.Create("Length1"), new NumericToken(bytes.Length));
        return new StreamToken(dictionary, data);
    }

    private sealed class FontProgram
    {
        internal FontProgram(string resource, string name, decimal[] bounds, decimal capHeight, decimal stemV)
        {
            Bytes = OrderFormTemplate.Resource(resource);
            Font = TrueTypeFontParser.Parse(new TrueTypeDataBytes(Bytes));
            Embedded = Compress(Bytes, embeddedFont: true);
            Name = NameToken.Create(name);
            Bounds = bounds;
            CapHeight = capHeight;
            StemV = stemV;
        }

        internal byte[] Bytes { get; }
        internal TrueTypeFont Font { get; }
        internal StreamToken Embedded { get; }
        internal NameToken Name { get; }
        internal decimal[] Bounds { get; }
        internal decimal CapHeight { get; }
        internal decimal StemV { get; }
    }

    private sealed class FontUse(FontProgram program)
    {
        private readonly Dictionary<Rune, ushort> codes = [];
        private readonly List<Rune> characters = [];
        internal FontProgram Program { get; } = program;

        internal byte[] Encode(string text)
        {
            var bytes = new byte[2 * text.Length];
            var length = 0;
            foreach (var character in text.EnumerateRunes())
            {
                if (!codes.TryGetValue(character, out var code))
                {
                    code = checked((ushort)(characters.Count + 1));
                    codes.Add(character, code);
                    characters.Add(character);
                }
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(length), code);
                length += 2;
            }
            return length == bytes.Length ? bytes : bytes[..length];
        }

        internal byte[] Glyphs()
        {
            var bytes = new byte[2 * (characters.Count + 1)];
            for (var i = 0; i < characters.Count; i++)
            {
                var glyph = Program.Font.WindowsUnicodeCMap.CharacterCodeToGlyphIndex(characters[i].Value);
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2 * (i + 1)), checked((ushort)glyph));
            }
            return bytes;
        }

        internal IToken[] Widths() => characters.Select(character =>
        {
            var width = Program.Font.TryGetAdvanceWidth(character.Value, out var advance)
                ? Math.Round(1000 * advance / Program.Font.GetUnitsPerEm(), 2) : 0;
            return (IToken)new NumericToken((decimal)width);
        }).ToArray();

        internal byte[] ToUnicode()
        {
            var cmap = new StringBuilder("""
                /CIDInit /ProcSet findresource begin
                12 dict begin
                begincmap
                /CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def
                /CMapName /Adobe-Identity-UCS def
                /CMapType 2 def
                1 begincodespacerange
                <0000> <FFFF>
                endcodespacerange
                """).AppendLine();

            // PDF CMaps limit a single bfchar block to 100 mappings.
            for (var start = 0; start < characters.Count; start += 100)
            {
                var count = Math.Min(100, characters.Count - start);
                cmap.Append(count).AppendLine(" beginbfchar");
                for (var i = start; i < start + count; i++)
                {
                    var unicode = Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(characters[i].ToString()));
                    cmap.Append('<').Append((i + 1).ToString("X4")).Append("> <").Append(unicode).AppendLine(">");
                }
                cmap.AppendLine("endbfchar");
            }
            cmap.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
            return Encoding.ASCII.GetBytes(cmap.ToString());
        }
    }
}
