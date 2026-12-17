using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NPOI.SS.UserModel;
using NPOI.SS.Util;
using NPOI.XSSF.UserModel;

namespace Portal.Infrastructure.Commercial.ProductionOrders;

// Geometry/static labels only. One projection supplies both exports.
internal static class OrderFormTemplate
{
    internal sealed record Box(double X,double Y,double W,double H,string Text,string Key,string Fill,
        double Size,bool Bold,string Align,bool Border,string Kind,string Color)
    {
        internal object? Value { get; init; }
        internal double PrintSize => Size * PrintScale;
    }
    private sealed record Definition(double Width,double Height,Box[] Cells);
    private static readonly Definition Layout=JsonSerializer.Deserialize<Definition>(Resource("Portal.OrderTemplate"),new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    internal const double PageWidth=595.2,PageHeight=841.8;
    // Excel stores margins in inches. PDF uses 72 points per inch.
    internal const double LeftMargin = 9 / 25.4, RightMargin = 6 / 25.4;
    internal const double TopMargin = 9 / 25.4, BottomMargin = 9 / 25.4;
    private const double HeaderFooterMargin = 8 / 25.4;
    // Native Excel points and printed A4 points differ by the scale of the FO-011 reference.
    private const double PrintScale = .532;
    // Calibrated against Excel's native A4 print area. Column units include Excel's padding.
    private const double ExcelColumnUnit = 5.7;
    private const double ExcelRowAdjustment = 1.024;
    internal const double LogoLeft = 43.39, LogoRight = 80.28, LogoHeight = 31.3;
    private static readonly CultureInfo FormCulture = CultureInfo.GetCultureInfo("es-CO");
    private static readonly Regex Dimension = new(@"^\s*([0-9]+(?:[.,][0-9]+)?)\s*(mm|cm|m|pulg(?:adas)?|in)?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex InkCounts = new(@"^\s*(?<front>[0-9]+)\s*[x×]\s*(?<back>[0-9]+)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static byte[] Resource(string name)
    {
        using var input=typeof(OrderFormTemplate).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("Missing order form resource: "+name);
        using var output=new MemoryStream();input.CopyTo(output);return output.ToArray();
    }
    internal static string Number(string? number)
    {
        var value=number?.Trim();
        if(string.IsNullOrEmpty(value))return "";
        // Explicitly assigned production number; never the internal tracking code.
        return Regex.IsMatch(value,@"^(?:OP[\s-]*)?\d+$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)
            ? "OP"+Regex.Replace(value,@"^OP[\s-]*","",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) : value;
    }
    private static string Normalize(string? text)=>string.Concat((text??"").Normalize(NormalizationForm.FormD)
        .Where(c=>CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark)).Trim().ToLowerInvariant();
    private static string? DimensionsInMillimeters(string? value, int dimensionCount)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        var parts = value.Split('x', 'X', '×');
        if (parts.Length != dimensionCount) return value;
        var matches = parts.Select(part => Dimension.Match(part)).ToArray();
        if (matches.Any(m => !m.Success)) return value;

        var units = matches.Select(m => m.Groups[2].Value.ToLowerInvariant()).ToArray();
        var sharedUnit = units.SkipLast(1).All(u => u.Length == 0) ? units[^1] : "";
        var converted = new string[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            var unit = units[i].Length == 0 ? sharedUnit : units[i];
            var factor = unit switch
            {
                "mm" => 1m, "cm" => 10m, "m" => 1000m,
                "pulg" or "pulgadas" or "in" => 25.4m, _ => 0m
            };
            if (factor == 0 || !decimal.TryParse(matches[i].Groups[1].Value.Replace(',', '.'),
                    NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var length) || length > decimal.MaxValue / factor)
                return value;
            converted[i] = (length * factor).ToString("0.############################", FormCulture);
        }
        return string.Join(" x ", converted);
    }
    internal static List<Box> Populate(ExternalOrderSnapshot s)
    {
        var c=s.Commercial;var p=s.Production;
        var v=new Dictionary<string,object?>
        {
            ["owner"]=s.CommercialOwner,["op"]=Number(c.CustomerOrderNumber),["quotation"]=c.QuotationNumber,
            ["requested"]=s.RequestedAt.HasValue?DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(s.RequestedAt.Value,TimeZoneInfo.FindSystemTimeZoneById("America/Bogota")).DateTime):null,
            ["delivery"]=c.DeliveryDate,["client"]=ProductionOrderTaxId.Display(c.ClientName,c.ClientNit),["product"]=c.ProductName,["reference"]=c.ReferenceNumber,
            ["purchase"]=c.ClientPurchaseOrder,["city"]=c.CityCountry,["address"]=c.Address,
            ["quantity"]=c.Quantity,["unit"]=c.UnitValue,["total"]=c.TotalValue,
            ["new"]=c.WorkType=="new",["repeat"]=c.WorkType=="repeat",["change"]=c.WorkType=="change",["replacement"]=c.WorkType=="replacement",
            ["proofYes"]=c.PrintColorProof,["proofNo"]=!c.PrintColorProof,["dieExisting"]=c.DieType=="existing",["dieNew"]=c.DieType=="new",
            ["observations"]=c.Observations,["open"]=DimensionsInMillimeters(c.OpenSize,2),["closed"]=DimensionsInMillimeters(c.ClosedSize,3),
            ["dieCode"]=p.DieNumber,["reception"]=c.ReceptionContact,["deliveryAddress"]=c.DeliveryAddress,["schedule"]=c.ReceptionSchedule,
            ["legal"]=c.LegalContractRequirements,["dispatch"]=c.DispatchDay,
            ["partialYes"]=c.PartialDelivery,["partialNo"]=!c.PartialDelivery,["partialQuantity"]=c.PartialDelivery?c.PartialDeliveryQuantity:null,
            ["certificatePhysical"]=c.QualityCertificateMode is "physical" or "both",["certificateDigital"]=c.QualityCertificateMode is "digital" or "both",
            ["technicalPhysical"]=c.TechnicalSheetMode is "physical" or "both",["technicalDigital"]=c.TechnicalSheetMode is "digital" or "both"
        };
        var machine=Normalize(p.DieMachine);
        v["dieAutomatic"]=machine is "automatica" or "automatic" or "maquina automatica";
        v["dieManual"]=machine is "manual" or "maquina manual";
        v["dieCylindrical"]=machine is "cilindrica" or "cylindrical" or "maquina cilindrica";
        var glue=Normalize(p.GlueType);
        var glues=new Dictionary<string,string[]>
        {
            ["glueLinear"]=["lineal","pega lineal"],["glueSingle"]=["sola","pega sola","solapa","pega solapa","pega de solapa"],
            ["glueAutomatic"]=["automatica","pega automatica","pega autom."],
            ["glueFour"]=["cuatro puntas","pega cuatro puntas"],["glueFold"]=["plegado"]
        };
        foreach(var o in glues)v[o.Key]=o.Value.Contains(glue);
        v["glueOther"]=glues.Values.Any(a=>a.Contains(glue))?null:p.GlueType;
        for(var i=0;i<s.Materials.Length;i++)
        {
            var m=s.Materials[i];
            foreach(var (k,value) in new (string,object?)[]{("material",m.Material),("weight",m.Weight),("caliber",m.Caliber),("sheetSize",m.SheetSize),("sheetQuantity",m.SheetQuantity),("cutSize",m.CutSize),("fraction",m.FractionPerSheet),("fit",m.FitPerFraction)})v[$"material.{i}.{k}"]=value;
        }
        for(var i=0;i<s.PrintLines.Length;i++)
        {
            var l=s.PrintLines[i];
            var inkCounts = InkCounts.Match(l.Inks ?? "");
            v[$"print.{i}.inks"] = inkCounts.Success ? inkCounts.Groups["front"].Value : l.Inks;
            if (inkCounts.Success)
            {
                v[$"print.{i}.inkSeparator"] = "X";
                v[$"print.{i}.inkExtra"] = inkCounts.Groups["back"].Value;
            }
            foreach(var (k,value) in new (string,object?)[]{("product",l.Product),("machine",l.Machine),("mounting",l.Mounting),
                ("process",string.Join("\n",new[]{l.Process,l.Specials}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct())),("shots",l.ShotsToProcess)})v[$"print.{i}.{k}"]=value;
        }
        for(var i=0;i<s.Finishes.Length;i++)
        {var f=s.Finishes[i];v[$"finish.{i}.specification"]=f.Specification;v[$"finish.{i}.front"]=f.Front;v[$"finish.{i}.back"]=f.Back;v[$"finish.{i}.reserve"]=f.Reserve;}
        var boxes=Layout.Cells.ToList();
        AddRows(boxes, s.Finishes.Length, 3, "finish");
        AddRows(boxes, Math.Max(s.Materials.Length, s.PrintLines.Length), 4, "material", "print");
        return boxes.Select(b => b with { Value = v.GetValueOrDefault(b.Key) }).ToList();
    }

    private static void AddRows(List<Box> boxes, int count, int formRows, params string[] groups)
    {
        if (count <= formRows) return;
        var last = boxes.Where(b => groups.Any(g => b.Key.StartsWith($"{g}.{formRows - 1}.", StringComparison.Ordinal))).ToArray();
        var rowHeight = last[0].H;
        var bottom = last[0].Y + rowHeight;
        var extraHeight = (count - formRows) * rowHeight;
        for (var i = 0; i < boxes.Count; i++)
        {
            var box = boxes[i];
            if (box.Y >= bottom - .01)
                boxes[i] = box with { Y = box.Y + extraHeight };
            else if ((box.Kind == "outline" || box.Key == "dieCode") && Math.Abs(box.Y + box.H - bottom) < .01)
                boxes[i] = box with { H = box.H + extraHeight };
        }
        for (var row = formRows; row < count; row++)
            foreach (var box in last)
                boxes.Add(box with { Y = bottom + (row - formRows) * rowHeight, Key = box.Key.Replace($".{formRows - 1}.", $".{row}.") });
    }
    internal static string Display(object? value,string key)=>value switch
    {
        null=>"",bool mark=>mark?"☑":"☐",DateOnly date=>date.ToString("d/M/yyyy",CultureInfo.InvariantCulture),
        decimal n=>(key=="total"?"$ ":"")+n.ToString("#,##0.########",FormCulture),_=>value.ToString()??""
    };
    internal static XSSFWorkbook Build(ExternalOrderSnapshot snapshot,bool approved)
    {
        var boxes=OrderFormPdf.Prepare(snapshot);var book=new XSSFWorkbook();var sheet=book.CreateSheet("Formato OP");
        // The same snapshot is rendered again for the preview and the email worker.
        book.GetProperties().CoreProperties.Created = (snapshot.RequestedAt ?? snapshot.ApprovedAt).UtcDateTime;
        var xs=boxes.SelectMany(b=>new[]{b.X,b.X+b.W}).DistinctBy(x=>Math.Round(x,2)).Order().ToArray();
        var rowEdges = boxes.SelectMany(b => new[] { b.Y, b.Y + b.H }).DistinctBy(y => Math.Round(y, 2)).Order().ToArray();
        // Very long fields still use one merged cell, with bounded native row heights beneath it.
        var boundaries = new List<double>();
        for (var i = 0; i < rowEdges.Length - 1; i++)
        {
            var height = rowEdges[i + 1] - rowEdges[i];
            var parts = (int)Math.Ceiling(height / (408 * PrintScale / ExcelRowAdjustment));
            for (var part = 0; part < parts; part++)
                boundaries.Add(rowEdges[i] + height * part / parts);
        }
        boundaries.Add(rowEdges[^1]);
        var ys = boundaries.ToArray();
        int Index(double[] a,double value)=>Enumerable.Range(0,a.Length).MinBy(i=>Math.Abs(a[i]-value));
        // OOXML width already includes cell padding. Subtracting padding a second
        // time makes every native Excel column narrower than the reference.
        for(var col=0;col<xs.Length-1;col++)sheet.SetColumnWidth(col,(int)Math.Round((xs[col+1]-xs[col])/PrintScale/ExcelColumnUnit*256));
        // Excel rounds physical row heights to screen pixels. Round cumulative
        // boundaries, not every height downward, so printing retains the full form.
        for (var row = 0; row < ys.Length - 1; row++)
        {
            var nativeHeight = (Math.Round((ys[row + 1] - ys[0]) / PrintScale / .75)
                - Math.Round((ys[row] - ys[0]) / PrintScale / .75)) * .75;
            sheet.CreateRow(row).HeightInPoints = (float)(Math.Round(nativeHeight * ExcelRowAdjustment * 4) / 4);
        }
        var styles=new Dictionary<string,ICellStyle>();
        foreach(var b in boxes.Where(b=>b.Kind!="outline"))
        {
            var r1=Index(ys,b.Y);var r2=Index(ys,b.Y+b.H)-1;var c1=Index(xs,b.X);var c2=Index(xs,b.X+b.W)-1;
            var styleKey=$"{b.Size}|{b.Bold}|{b.Fill}|{b.Align}|{b.Border}|{b.Color}|{b.Kind}|{b.Key}|{b.Text}";
            if(!styles.TryGetValue(styleKey,out var style))
            {
                var s=(XSSFCellStyle)book.CreateCellStyle();var font=(XSSFFont)book.CreateFont();font.FontName=b.Kind=="check"?"Segoe UI Symbol":"Calibri";
                font.FontHeightInPoints=b.Size;font.IsBold=b.Bold;font.SetColor(new XSSFColor{RGB=Convert.FromHexString(b.Color)});s.SetFont(font);
                s.WrapText = b.Key.Length > 0 || b.Text.Contains('\n');
                s.VerticalAlignment=VerticalAlignment.Center;s.Alignment=b.Align=="right"?HorizontalAlignment.Right:b.Align=="left"?HorizontalAlignment.Left:HorizontalAlignment.Center;
                s.SetFillForegroundColor(new XSSFColor{RGB=Convert.FromHexString(b.Fill)});s.FillPattern=FillPattern.SolidForeground;
                if(b.Border)s.BorderTop=s.BorderBottom=s.BorderLeft=s.BorderRight=BorderStyle.Thin;
                s.DataFormat=0;styles[styleKey]=style=s;
            }
            for(var r=r1;r<=r2;r++)for(var col=c1;col<=c2;col++){var cell=sheet.GetRow(r).CreateCell(col);cell.CellStyle=style;cell.SetBlank();}
            if(r2>r1||c2>c1)sheet.AddMergedRegion(new CellRangeAddress(r1,r2,c1,c2));
            var target=sheet.GetRow(r1).GetCell(c1);var value=b.Key.Length==0?b.Text:b.Value;
            if(b.Kind=="check")target.SetCellValue(value is true?"☑":"☐");
            else if(value is decimal n)
            {target.SetCellValue((double)n);var ns=book.CreateCellStyle();ns.CloneStyleFrom(style);ns.DataFormat=book.CreateDataFormat().GetFormat((b.Key=="total"?"\"$\" ":"")+(decimal.Truncate(n)==n?"#,##0":"#,##0.########"));target.CellStyle=ns;}
            else if(value is DateOnly date)
            {target.SetCellValue(date.ToDateTime(TimeOnly.MinValue));var ds=book.CreateCellStyle();ds.CloneStyleFrom(style);ds.DataFormat=book.CreateDataFormat().GetFormat("d/m/yyyy");target.CellStyle=ds;}
            else if(!string.IsNullOrEmpty(value?.ToString()))target.SetCellValue(value.ToString());
        }
        foreach(var b in boxes.Where(b=>b.Kind=="outline"))
        {
            var r1=Index(ys,b.Y);var r2=Index(ys,b.Y+b.H)-1;var c1=Index(xs,b.X);var c2=Index(xs,b.X+b.W)-1;
            for(var r=r1;r<=r2;r++)for(var col=c1;col<=c2;col++)
            {
                if(r!=r1&&r!=r2&&col!=c1&&col!=c2)continue;
                var cell=sheet.GetRow(r).GetCell(col)??sheet.GetRow(r).CreateCell(col);var style=book.CreateCellStyle();style.CloneStyleFrom(cell.CellStyle);
                if(r==r1)style.BorderTop=BorderStyle.Medium;if(r==r2)style.BorderBottom=BorderStyle.Medium;
                if(col==c1)style.BorderLeft=BorderStyle.Medium;if(col==c2)style.BorderRight=BorderStyle.Medium;cell.CellStyle=style;
            }
        }
        var drawing=sheet.CreateDrawingPatriarch();var anchor=book.GetCreationHelper().CreateClientAnchor();
        anchor.Col1=Enumerable.Range(0,xs.Length-1).Last(i=>xs[i]<=LogoLeft);anchor.Col2=Enumerable.Range(0,xs.Length-1).Last(i=>xs[i]<=LogoRight);
        anchor.Dx1=(int)((LogoLeft-xs[anchor.Col1])/PrintScale*12700);anchor.Dx2=(int)((LogoRight-xs[anchor.Col2])/PrintScale*12700);
        anchor.Row1=0;anchor.Row2=Index(ys,boxes.Single(b=>b.Kind=="logo").Y+LogoHeight);
        drawing.CreatePicture(anchor,book.AddPicture(Resource("Portal.OrderLogo"),PictureType.PNG));
        sheet.DisplayGridlines=false;sheet.PrintSetup.PaperSize=9;sheet.PrintSetup.Landscape=false;sheet.FitToPage=true;
        sheet.PrintSetup.FitWidth=1;sheet.PrintSetup.FitHeight=1;
        sheet.SetMargin(MarginType.LeftMargin, LeftMargin);
        sheet.SetMargin(MarginType.RightMargin, RightMargin);
        sheet.SetMargin(MarginType.TopMargin, TopMargin);
        sheet.SetMargin(MarginType.BottomMargin, BottomMargin);
        sheet.PrintSetup.HeaderMargin = HeaderFooterMargin;
        sheet.PrintSetup.FooterMargin = HeaderFooterMargin;
        book.SetPrintArea(0,0,xs.Length-2,0,ys.Length-2);
        return book;
    }
    internal static byte[] Excel(ExternalOrderSnapshot snapshot,bool approved)
    {using var book=Build(snapshot,approved);using var output=new MemoryStream();book.Write(output,leaveOpen:true);return output.ToArray();}
}
