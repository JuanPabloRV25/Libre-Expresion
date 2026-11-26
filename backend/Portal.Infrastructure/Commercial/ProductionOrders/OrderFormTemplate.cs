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
    { internal object? Value { get; init; } }
    private sealed record Definition(double Width,double Height,Box[] Cells);
    private static readonly Definition Layout=JsonSerializer.Deserialize<Definition>(Resource("Portal.OrderTemplate"),new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    internal const double PageWidth=595.2,PageHeight=841.8;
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
    private static string SizeLabel(string name,string dimensions,string? value)
    {
        var units=Regex.Matches(value??"", @"(?<![A-Za-z])(?:mm|cm|m|pulg(?:adas)?|in)(?![A-Za-z])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)
            .Select(m=>m.Value.ToLowerInvariant()).Distinct().ToArray();
        return name+(units.Length==1?" ("+units[0]+")":"")+"\n"+dimensions;
    }
    internal static List<Box> Populate(ExternalOrderSnapshot s)
    {
        var c=s.Commercial;var p=s.Production;
        var v=new Dictionary<string,object?>
        {
            ["owner"]=s.CommercialOwner,["op"]=Number(c.CustomerOrderNumber),["quotation"]=c.QuotationNumber,
            ["requested"]=s.RequestedAt.HasValue?DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(s.RequestedAt.Value,TimeZoneInfo.FindSystemTimeZoneById("America/Bogota")).DateTime):null,
            ["delivery"]=c.DeliveryDate,["client"]=c.ClientName,["product"]=c.ProductName,["reference"]=c.ReferenceNumber,
            ["purchase"]=c.ClientPurchaseOrder,["city"]=c.CityCountry,["address"]=c.Address,
            ["quantity"]=c.Quantity,["unit"]=c.UnitValue,["total"]=c.TotalValue,
            ["new"]=c.WorkType=="new",["repeat"]=c.WorkType=="repeat",["change"]=c.WorkType=="change",["replacement"]=c.WorkType=="replacement",
            ["proofYes"]=c.PrintColorProof,["proofNo"]=!c.PrintColorProof,["dieExisting"]=c.DieType=="existing",["dieNew"]=c.DieType=="new",
            ["observations"]=c.Observations,["open"]=c.OpenSize,["closed"]=c.ClosedSize,
            ["openLabel"]=SizeLabel("TAMAÑO ABIERTO","LARGO X ANCHO",c.OpenSize),["closedLabel"]=SizeLabel("TAMAÑO CERRADO","LARGO X ANCHO X ALTO",c.ClosedSize),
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
            ["glueLinear"]=["lineal","pega lineal"],["glueSingle"]=["sola","pega sola","pega de solapa"],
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
            foreach(var (k,value) in new (string,object?)[]{("product",l.Product),("machine",l.Machine),("mounting",l.Mounting),("inks",l.Inks),
                ("process",string.Join("\n",new[]{l.Process,l.Specials}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct())),("shots",l.ShotsToProcess)})v[$"print.{i}.{k}"]=value;
        }
        for(var i=0;i<s.Finishes.Length;i++)
        {var f=s.Finishes[i];v[$"finish.{i}.specification"]=f.Specification;v[$"finish.{i}.front"]=f.Front;v[$"finish.{i}.back"]=f.Back;v[$"finish.{i}.reserve"]=f.Reserve;}
        var boxes=Layout.Cells.ToList();
        var extra=Math.Max(0,Math.Max(s.Materials.Length,s.PrintLines.Length)-4);
        var extraFinish=Math.Max(0,s.Finishes.Length-3);
        if(extra>0)
        {
            var last=Layout.Cells.Where(b=>b.Key.StartsWith("material.3.")||b.Key.StartsWith("print.3.")).ToArray();
            for(var i=0;i<extra;i++)foreach(var b in last)boxes.Add(b with{Y=458.42+22.7*i,H=22.7,Key=b.Key.Replace(".3.","."+(i+4)+".")});
        }
        if(extraFinish>0)
        {
            var last=Layout.Cells.Where(b=>b.Key.StartsWith("finish.2.")).ToArray();
            for(var i=0;i<extraFinish;i++)foreach(var b in last)boxes.Add(b with{Y=549.41+20.2*i,H=20.2,Key=b.Key.Replace(".2.","."+(i+3)+".")});
        }
        return boxes.Select(b=>
        {
            var y=b.Y;var h=b.H;
            if(!b.Key.StartsWith("material.")&&!b.Key.StartsWith("print.")&&b.Y>=458.42)y+=extra*22.7;
            if(!b.Key.StartsWith("finish.")&&b.Y>=549.41)y+=extraFinish*20.2;
            if(b.Y==488.79&&b.H>50&&b.X>=285.89)h+=extraFinish*20.2;
            return b with{Y=y,H=h,Value=v.GetValueOrDefault(b.Key)};
        }).ToList();
    }
    internal static string Display(object? value,string key)=>value switch
    {
        null=>"",bool mark=>mark?"☑":"☐",DateOnly date=>date.ToString("d/M/yyyy",CultureInfo.InvariantCulture),
        decimal n=>(key=="total"?"$ ":"")+n.ToString("#,##0.########",CultureInfo.GetCultureInfo("es-CO")),_=>value.ToString()??""
    };
    internal static XSSFWorkbook Build(ExternalOrderSnapshot snapshot,bool approved)
    {
        var boxes=OrderFormPdf.Prepare(snapshot);var book=new XSSFWorkbook();var sheet=book.CreateSheet("Formato OP");
        var xs=boxes.SelectMany(b=>new[]{b.X,b.X+b.W}).DistinctBy(x=>Math.Round(x,2)).Order().ToArray();
        var ys=boxes.SelectMany(b=>new[]{b.Y,b.Y+b.H}).DistinctBy(y=>Math.Round(y,2)).Order().ToArray();
        int Index(double[] a,double value)=>Enumerable.Range(0,a.Length).MinBy(i=>Math.Abs(a[i]-value));
        // OOXML width already includes cell padding. Subtracting padding a second
        // time makes every native Excel column narrower than the reference.
        for(var col=0;col<xs.Length-1;col++)sheet.SetColumnWidth(col,(int)Math.Round((xs[col+1]-xs[col])/5.25*256));
        // Excel rounds physical row heights to screen pixels. Round cumulative
        // boundaries, not every height downward, so printing retains the full form.
        for(var row=0;row<ys.Length-1;row++)sheet.CreateRow(row).HeightInPoints=(float)
            ((Math.Round((ys[row+1]-ys[0])/.75)-Math.Round((ys[row]-ys[0])/.75))*.75);
        var styles=new Dictionary<string,ICellStyle>();
        foreach(var b in boxes.Where(b=>b.Kind!="outline"))
        {
            var r1=Index(ys,b.Y);var r2=Index(ys,b.Y+b.H)-1;var c1=Index(xs,b.X);var c2=Index(xs,b.X+b.W)-1;
            var styleKey=$"{b.Size}|{b.Bold}|{b.Fill}|{b.Align}|{b.Border}|{b.Color}|{b.Kind}|{b.Key}|{b.Text}";
            if(!styles.TryGetValue(styleKey,out var style))
            {
                var s=(XSSFCellStyle)book.CreateCellStyle();var font=(XSSFFont)book.CreateFont();font.FontName=b.Kind=="check"?"Segoe UI Symbol":"Calibri";
                var size=b.Size;
                if(b.Key.Length==0&&b.Text.Contains('\n'))
                {var lines=b.Text.Split('\n');size=Math.Min(size,(b.H-1)/(lines.Length*1.2));}
                font.FontHeightInPoints=b.Kind=="check"?10:size;font.IsBold=b.Bold;font.SetColor(new XSSFColor{RGB=Convert.FromHexString(b.Color)});s.SetFont(font);
                s.WrapText=b.Key.Length>0||b.Text.Contains('\n')||b.Text.StartsWith("NOTA:");s.ShrinkToFit=!s.WrapText;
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
                if(r==r1)style.BorderTop=BorderStyle.Thin;if(r==r2)style.BorderBottom=BorderStyle.Thin;
                if(col==c1)style.BorderLeft=BorderStyle.Thin;if(col==c2)style.BorderRight=BorderStyle.Thin;cell.CellStyle=style;
            }
        }
        var drawing=sheet.CreateDrawingPatriarch();var anchor=book.GetCreationHelper().CreateClientAnchor();
        anchor.Col1=Enumerable.Range(0,xs.Length-1).Last(i=>xs[i]<=44.8);anchor.Col2=Enumerable.Range(0,xs.Length-1).Last(i=>xs[i]<=82.6);
        anchor.Dx1=(int)((44.8-xs[anchor.Col1])*12700);anchor.Dx2=(int)((82.6-xs[anchor.Col2])*12700);
        anchor.Row1=0;anchor.Row2=Index(ys,60);
        drawing.CreatePicture(anchor,book.AddPicture(Resource("Portal.OrderLogo"),PictureType.PNG));
        sheet.DisplayGridlines=false;sheet.PrintSetup.PaperSize=9;sheet.PrintSetup.Landscape=false;sheet.FitToPage=true;
        sheet.PrintSetup.FitWidth=1;sheet.PrintSetup.FitHeight=1;
        sheet.SetMargin(MarginType.LeftMargin,26/72d);sheet.SetMargin(MarginType.RightMargin,(PageWidth-570.59)/72);
        sheet.SetMargin(MarginType.TopMargin,26/72d);sheet.SetMargin(MarginType.BottomMargin,(PageHeight-755)/72);
        book.SetPrintArea(0,0,xs.Length-2,0,ys.Length-2);
        return book;
    }
    internal static byte[] Excel(ExternalOrderSnapshot snapshot,bool approved)
    {using var book=Build(snapshot,approved);using var output=new MemoryStream();book.Write(output,leaveOpen:true);return output.ToArray();}
}
