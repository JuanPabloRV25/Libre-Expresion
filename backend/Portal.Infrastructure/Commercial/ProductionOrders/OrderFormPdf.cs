using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Portal.Infrastructure.Commercial.ProductionOrders;

internal static class OrderFormPdf
{
    internal static List<OrderFormTemplate.Box> Prepare(ExternalOrderSnapshot snapshot)
    {
        var builder=new PdfDocumentBuilder();var regular=builder.AddTrueTypeFont(OrderFormTemplate.Resource("Portal.OrderFont"));
        var bold=builder.AddTrueTypeFont(OrderFormTemplate.Resource("Portal.OrderFontBold"));var page=builder.AddPage(OrderFormTemplate.PageWidth,OrderFormTemplate.PageHeight);
        var boxes=OrderFormTemplate.Populate(snapshot);
        foreach(var key in boxes.Where(b=>b.Kind=="text"&&b.Key.Length>0&&b.Value is string).OrderBy(b=>b.Y).Select(b=>b.Key).ToArray())
        {
            var b=boxes.Single(x=>x.Key==key);var text=OrderFormTemplate.Display(b.Value,b.Key);var line="";var count=0;
            double Measure(string value){var letters=page.MeasureText(value,(decimal)b.PrintSize,new PdfPoint(0,0),b.Bold?bold:regular);return letters.Count==0?0:(double)letters.Max(l=>l.GlyphRectangle.Right);}
            foreach(var paragraph in text.Replace("\r","").Split('\n'))
            {
                line="";
                foreach(var word in paragraph.Split(' ',StringSplitOptions.RemoveEmptyEntries))
                {
                    if(Measure(line.Length==0?word:line+" "+word)<=b.W-1){line=line.Length==0?word:line+" "+word;continue;}
                    if(line.Length>0){count++;line="";}
                    foreach(var letter in word){if(line.Length>0&&Measure(line+letter)>b.W-1){count++;line="";}line+=letter;}
                }
                count++;
            }
            var need=count*(b.PrintSize+1.2)+4;if(need<=b.H+.01)continue;
            var end=b.Y+b.H;var extra=need-b.H;
            boxes=boxes.Select(x=>x.Y>=end-.01?x with{Y=x.Y+extra}:x.Y<end-.01&&x.Y+x.H>=end-.01?x with{H=x.H+extra}:x).ToList();
        }
        return boxes;
    }
    internal static byte[] Render(ExternalOrderSnapshot snapshot,bool approved)
    {
        using var output=new MemoryStream();
        var fontWriter=new OrderFormFontWriter();
        using var builder=new PdfDocumentBuilder(output,tokenWriter:fontWriter);
        var regularSlot=builder.AddStandard14Font(Standard14Font.Helvetica);
        var boldSlot=builder.AddStandard14Font(Standard14Font.HelveticaBold);
        using var measurement=new PdfDocumentBuilder();
        var regular=measurement.AddTrueTypeFont(OrderFormFontWriter.FontBytes(false));
        var bold=measurement.AddTrueTypeFont(OrderFormFontWriter.FontBytes(true));
        const double width=OrderFormTemplate.PageWidth,height=OrderFormTemplate.PageHeight;
        var measurementPage=measurement.AddPage(width,height);
        var page=builder.AddPage(width,height);var boxes=Prepare(snapshot);
        double Measure(string text,decimal size,bool heavy)
        {var letters=measurementPage.MeasureText(text,size,new PdfPoint(0,0),heavy?bold:regular);return letters.Count==0?0:(double)letters.Max(l=>l.GlyphRectangle.Right);}
        string[] Wrap(string text,double available,decimal size,bool heavy)
        {
            var lines=new List<string>();
            foreach(var paragraph in text.Replace("\r","").Split('\n'))
            {
                var line="";
                foreach(var word in paragraph.Split(' ',StringSplitOptions.RemoveEmptyEntries))
                {
                    var next=line.Length==0?word:line+" "+word;
                    if(Measure(next,size,heavy)<=available){line=next;continue;}
                    if(line.Length>0){lines.Add(line);line="";}
                    foreach(var letter in word){if(line.Length>0&&Measure(line+letter,size,heavy)>available){lines.Add(line);line="";}line+=letter;}
                }
                lines.Add(line);
            }
            return lines.ToArray();
        }
        // Align the reference frame with the printable area without stretching rows or type.
        var leftEdge = boxes.Min(b => b.X);
        var referenceWidth = boxes.Max(b => b.X + b.W) - leftEdge;
        const double printableWidth = width - 72 * (OrderFormTemplate.LeftMargin + OrderFormTemplate.RightMargin);
        var horizontalScale = printableWidth / referenceWidth;
        double PrintX(double x) => OrderFormTemplate.LeftMargin * 72 + (x - leftEdge) * horizontalScale;
        var firstOffset = boxes.Min(b => b.Y) - OrderFormTemplate.TopMargin * 72;
        var pageOffset = firstOffset;
        void Draw(OrderFormTemplate.Box b)
        {
            b = b with { X = PrintX(b.X), W = b.W * horizontalScale };
            var y=b.Y-pageOffset;var bottom=height-y-b.H;
            if(b.Kind!="outline"&&b.Fill!="FFFFFF")
            {var rgb=Convert.FromHexString(b.Fill);page.SetTextAndFillColor(rgb[0],rgb[1],rgb[2]);page.DrawRectangle(new PdfPoint(b.X,bottom),(decimal)b.W,(decimal)b.H,0,fill:true);}
            if(b.Border){page.SetStrokeColor(0,0,0);page.DrawRectangle(new PdfPoint(b.X,bottom),(decimal)b.W,(decimal)b.H,b.Kind=="outline"?1.1m:.5m);}
            if(b.Kind=="outline")return;
            if(b.Kind=="logo")
            {
                page.AddPng(OrderFormTemplate.Resource("Portal.OrderLogo"), new PdfRectangle(
                    PrintX(OrderFormTemplate.LogoLeft),height-y-OrderFormTemplate.LogoHeight,PrintX(OrderFormTemplate.LogoRight),height-y));
                return;
            }
            if(b.Kind=="check")
            {
                var left=b.X+(b.W-7)/2;var low=bottom+(b.H-7)/2;var mark=b.Value is true;
                page.SetStrokeColor(0,0,0);page.SetTextAndFillColor(0,0,0);page.DrawRectangle(new PdfPoint(left,low),7,7,.8m,fill:mark);
                if(mark){page.SetStrokeColor(255,255,255);page.DrawLine(new PdfPoint(left+1.2,low+3.5),new PdfPoint(left+3,low+1.8),.8m);page.DrawLine(new PdfPoint(left+3,low+1.8),new PdfPoint(left+6,low+5.5),.8m);}return;
            }
            var text=b.Key.Length==0?b.Text:OrderFormTemplate.Display(b.Value,b.Key);
            if(string.IsNullOrEmpty(text))return;
            var size=(decimal)b.PrintSize;var lines=Wrap(text,b.W-1,size,b.Bold);
            while(lines.Length*((double)size+.4)+.6>b.H&&size>4.4m){size-=.2m;lines=Wrap(text,b.W-1,size,b.Bold);}
            var color=Convert.FromHexString(b.Color);page.SetTextAndFillColor(color[0],color[1],color[2]);
            var block=lines.Length*((double)size+1.2);var top=y+Math.Max(0,(b.H-block)/2);
            for(var i=0;i<lines.Length;i++)
            {
                var line=lines[i];var length=Measure(line,size,b.Bold);
                var left=b.X+(b.Align=="left"?.5:b.Align=="right"?Math.Max(.5,b.W-length-.5):Math.Max(.5,(b.W-length)/2));
                fontWriter.AddText(page,line,size,new PdfPoint(left,height-top-(double)size*.83-i*((double)size+1.2)),b.Bold?boldSlot:regularSlot,b.Bold);
            }
        }
        // Ordinary forms remain one A4 page, with no footer or approval metadata.
        var header = boxes.Where(b => b.Y < 61).ToArray();
        // The repeated two-line instruction extends below the logo and title.
        var continuationTop = header.Max(b => b.Y + b.H) - firstOffset + 3;
        const double printableBottom = height - 72 * OrderFormTemplate.BottomMargin;
        foreach(var band in boxes.GroupBy(b=>b.Y).OrderBy(g=>g.Key))
        {
            var top = band.Key - pageOffset;
            if (top + band.Max(b => b.H) > printableBottom && top > continuationTop + .01)
            {
                page=builder.AddPage(width,height);
                pageOffset=firstOffset;
                foreach(var head in header)Draw(head);
                pageOffset = band.Key - continuationTop;
            }
            foreach(var b in band)Draw(b);
        }
        return builder.Build();
    }
}
