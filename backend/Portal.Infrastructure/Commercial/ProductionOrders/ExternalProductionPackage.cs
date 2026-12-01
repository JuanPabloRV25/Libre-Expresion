using System.Globalization;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Portal.Application.Commercial.ProductionOrders;
using Portal.Application.Notifications;
using Portal.Domain.Commercial.ProductionOrders;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace Portal.Infrastructure.Commercial.ProductionOrders;

public sealed record ExternalFile(Guid Id, string StorageKey, string Name, string Type, string ContentType, long Size, string Sha256);
public sealed record ExternalOrderSnapshot(string Code, int OrderVersion, string CommercialOwner, string ApprovedBy,
    DateTimeOffset ApprovedAt, CommercialOrderDto Commercial, ProductionOrderDataDto Production,
    ProductionOrderMaterialDto[] Materials, ProductionOrderPrintLineDto[] PrintLines, ProductionOrderFinishDto[] Finishes,
    ExternalFile[] Files, string[] NotApplicable)
{
    public int RevisionNumber { get; init; } = 1;
    public DateTimeOffset? RequestedAt { get; init; }
}
public sealed class ExternalPackageException(string message) : Exception(message);

public sealed class ExternalProductionPackage(IProductionOrderDocumentStorage storage)
{
    public const long MaximumBytes = 15 * 1024 * 1024;
    internal static string DestinationSummary(string destination) => destination.Length <= 150 ? destination
        : $"{destination.Split(", ").Length} destinatarios (lista completa en auditoría)";
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("es-CO");
    public static ExternalOrderSnapshot Snapshot(ProductionOrderDetailDto d, IEnumerable<ProductionOrderDocument> documents, string approvedBy, DateTimeOffset now)
    {
        var noPurchase = d.Checklist.PurchaseOrder == "notApplicable"; var noDesign = d.Checklist.Design == "notApplicable";
        var files = documents.Where(f => f.IsActive && !(noPurchase && f.Type == ProductionOrderDocumentType.PurchaseOrder)
            && !(noDesign && f.Type == ProductionOrderDocumentType.Design)).OrderBy(f => f.Type).ThenBy(f => f.UploadedAt)
            .Select((f, i) => new ExternalFile(f.Id, f.StorageKey, $"{i + 1:00}_{ProductionOrderFileValidator.SanitizeFileName(f.OriginalFileName)}",
                f.Type switch { ProductionOrderDocumentType.Quotation => "Cotización", ProductionOrderDocumentType.PurchaseOrder => "Orden de compra", _ => "Diseño / arte" },
                f.ContentType, f.Size, f.Sha256)).ToArray();
        var notApplicable = new List<string>(); if (noPurchase) notApplicable.Add("Orden de compra: No aplica"); if (noDesign) notApplicable.Add("Diseño / arte: No requerido");
        return new(d.Code, d.Version + 1, d.CommercialOwner.Name, approvedBy.Trim(), now, d.Commercial, d.Production,
            d.Materials.ToArray(), d.PrintLines.ToArray(), d.Finishes.ToArray(), files, notApplicable.ToArray()) { RevisionNumber = d.RevisionNumber, RequestedAt = d.CreatedAt };
    }
    public static string FileName(ExternalOrderSnapshot s, string extension) => s.Code + (s.RevisionNumber > 1 ? $"-V{s.RevisionNumber}" : "") + "." + extension;
    public static string Subject(ExternalOrderSnapshot s) => $"Orden de producción {s.Code} | Pedido {s.Commercial.CustomerOrderNumber ?? "por asignar"} | Versión {s.RevisionNumber}".Replace("\r", " ").Replace("\n", " ");
    private static string E(string? text) => WebUtility.HtmlEncode(text ?? "");
    private static string Value(object? value) => value switch {
        null => "Sin dato registrado", bool b => b ? "Sí" : "No", DateOnly d => d.ToString("dd/MM/yyyy"),
        DateTimeOffset d => TimeZoneInfo.ConvertTime(d, TimeZoneInfo.FindSystemTimeZoneById("America/Bogota")).ToString("dd/MM/yyyy HH:mm"),
        decimal n => n.ToString("#,##0.########", Culture), _ => Translate(value.ToString()!) };
    private static string Translate(string text) => text switch {
        "new" => "Trabajo nuevo", "change" => "Cambio", "repeat" => "Repetición", "replacement" => "Reposición", "unspecified" => "Sin definir",
        "none" => "No aplica", "existing" => "Existente", "physical" => "Físico", "digital" => "Digital", "both" => "Físico y digital", _ => string.IsNullOrWhiteSpace(text) ? "Sin dato registrado" : text };
    private static readonly Dictionary<string, string> Labels = new() {
        ["CustomerOrderNumber"]="Número de pedido", ["QuotationNumber"]="Cotización", ["DeliveryDate"]="Fecha de entrega", ["ClientName"]="Cliente", ["ProductName"]="Producto",
        ["ReferenceNumber"]="Referencia", ["ClientPurchaseOrder"]="Orden de compra del cliente", ["Quantity"]="Cantidad pedida", ["UnitValue"]="Valor unitario", ["TotalValue"]="Valor total",
        ["CityCountry"]="Ciudad / país", ["Address"]="Dirección", ["WorkType"]="Tipo de trabajo", ["PrintColorProof"]="Prueba de color", ["DieType"]="Troquel",
        ["OpenSize"]="Tamaño abierto", ["ClosedSize"]="Tamaño cerrado", ["Observations"]="Observaciones", ["AdditionalSpecifications"]="Especificaciones adicionales",
        ["ReceptionContact"]="Contacto de recepción", ["DeliveryAddress"]="Dirección de entrega", ["ReceptionSchedule"]="Horario de recepción", ["PartialDelivery"]="Entrega parcial",
        ["PartialDeliveryQuantity"]="Cantidad de entrega parcial", ["LegalContractRequirements"]="Requisitos legales / contractuales", ["DispatchDay"]="Día de despacho",
        ["QualityCertificateMode"]="Certificado de calidad", ["TechnicalSheetMode"]="Ficha técnica", ["Material"]="Material", ["Weight"]="Gramaje", ["Caliber"]="Calibre",
        ["OptionalSpecifications"]="Especificaciones del material", ["SheetSize"]="Tamaño de pliego", ["SheetQuantity"]="Cantidad de pliegos", ["CutSize"]="Tamaño de corte",
        ["FractionPerSheet"]="Fracciones por pliego", ["FitPerFraction"]="Cabidas por fracción", ["TotalCutQuantity"]="Cantidad total cortada", ["ConformingQuantity"]="Cantidad conforme",
        ["NonConformingQuantity"]="Cantidad no conforme", ["Product"]="Producto", ["Inks"]="Tintas", ["Process"]="Proceso", ["Specials"]="Especiales", ["Machine"]="Máquina",
        ["Mounting"]="Montaje", ["ShotsToProcess"]="Tiros por procesar", ["Specification"]="Acabado", ["Front"]="Tiro", ["Back"]="Retiro", ["Reserve"]="Reserva",
        ["TotalProcessed"]="Total procesado", ["PlanningDate"]="Fecha de planeación", ["PlanningManager"]="Responsable de planeación", ["MaterialCutDate"]="Fecha de corte",
        ["CuttingManager"]="Responsable de corte", ["PrintStartShift1"]="Inicio impresión turno 1", ["PrintingManagerShift1"]="Responsable impresión turno 1",
        ["PrintStartShift2"]="Inicio impresión turno 2", ["PrintingManagerShift2"]="Responsable impresión turno 2", ["FinishingStart"]="Inicio de acabados", ["FinishingManager"]="Responsable de acabados",
        ["DieCutStart"]="Inicio de troquelado", ["DieCutManager"]="Responsable de troquelado", ["DieMachine"]="Máquina de troquelado", ["DieNumber"]="Número de troquel",
        ["DieTotalProcessed"]="Total troquelado", ["DieConforming"]="Troquelado conforme", ["DieNonConforming"]="Troquelado no conforme", ["GluingStart"]="Inicio de pegado",
        ["GluingManager"]="Responsable de pegado", ["GlueType"]="Tipo de pegante", ["GlueTotalProcessed"]="Total pegado", ["GlueConforming"]="Pegado conforme",
        ["GlueNonConforming"]="Pegado no conforme", ["QualityReviewDate"]="Fecha de revisión de calidad", ["QualityReviewer"]="Responsable de calidad",
        ["QualityApproved"]="Calidad aprobada", ["QualityNotes"]="Observaciones de calidad" };
    public static IEnumerable<(string Section, (string Label, string Value)[] Rows)> Sections(ExternalOrderSnapshot s, bool approved = true)
    {
        (string, string)[] Fields(object data) => data.GetType().GetProperties()
            .Where(p => p.Name is not ("Id" or "Position" or nameof(CommercialOrderDto.ClientNit)))
            .Select(p => (Labels.TryGetValue(p.Name, out var label) ? label : throw new InvalidOperationException("Missing PDF label: " + p.Name),
                p.Name == "PartialDeliveryQuantity" && !s.Commercial.PartialDelivery ? "No aplica"
                    : p.Name == "DieType" && p.GetValue(data)?.ToString() == "new" ? "Nuevo" : Value(p.GetValue(data)))).ToArray();
        yield return (approved ? "Identificación y aprobación" : "Identificación de la orden", [("OP", s.Code), (approved ? "Versión aprobada" : "Versión actual", s.RevisionNumber.ToString()), ("Responsable comercial", s.CommercialOwner), (approved ? "Aprobada por" : "Consultada por", s.ApprovedBy), (approved ? "Fecha de aprobación" : "Fecha de descarga", Value(s.ApprovedAt))]);
        yield return ("Información comercial y despacho", Fields(s.Commercial));
        if (s.Materials.Length == 0) yield return ("Materiales", [("Materiales", "Sin filas registradas")]);
        for (var i = 0; i < s.Materials.Length; i++) yield return ($"Material {i + 1}", Fields(s.Materials[i]));
        if (s.PrintLines.Length == 0) yield return ("Impresión", [("Impresión", "Sin filas registradas")]);
        for (var i = 0; i < s.PrintLines.Length; i++) yield return ($"Impresión {i + 1}", Fields(s.PrintLines[i]));
        if (s.Finishes.Length == 0) yield return ("Acabados", [("Acabados", "Sin filas registradas")]);
        for (var i = 0; i < s.Finishes.Length; i++) yield return ($"Acabado {i + 1}", Fields(s.Finishes[i]));
        yield return (approved ? "Ejecución registrada al aprobar" : "Ejecución registrada", s.Production.GetType().GetProperties().All(p => p.GetValue(s.Production) is null)
            ? [("Ejecución", approved ? "Sin datos de ejecución registrados al aprobar esta OP" : "Sin datos de ejecución registrados")] : Fields(s.Production));
        yield return ("Paquete documental", s.Files.Select(f => (f.Type, $"{f.Name} ({f.Size.ToString("N0", Culture)} bytes)")).Concat(s.NotApplicable.Select(n => ("Aplicabilidad", n))).ToArray());
    }

    public byte[] Pdf(ExternalOrderSnapshot snapshot, bool approved = true) => OrderFormPdf.Render(snapshot, approved);

    public EmailAttachment[] OrderAttachments(ExternalOrderSnapshot snapshot) =>
    [
        new(FileName(snapshot, "pdf"), "application/pdf", Pdf(snapshot)),
        new(FileName(snapshot, "xlsx"), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", OrderFormTemplate.Excel(snapshot, approved: true))
    ];

    public async Task<EmailMessage> Message(ExternalOrderSnapshot snapshot, string recipient, Guid deliveryId, CancellationToken ct)
    {
        if (snapshot.Files.Sum(f => f.Size) > MaximumBytes) throw new ExternalPackageException("El paquete documental supera 15 MB. No se enviaron archivos parciales.");
        var attachments = OrderAttachments(snapshot).ToList();
        long bytes = attachments.Sum(a => a.Bytes.LongLength);
        if (bytes + snapshot.Files.Sum(f => f.Size) > MaximumBytes)
            throw new ExternalPackageException("El paquete supera 15 MB. Ajusta los archivos antes de enviarlo.");
        foreach (var f in snapshot.Files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await using var stream = await storage.OpenReadAsync(f.StorageKey, ct); using var buffer = new MemoryStream();
                var chunk = new byte[81920]; int count;
                while ((count = await stream.ReadAsync(chunk, ct)) > 0)
                { bytes += count; if (bytes > MaximumBytes) throw new ExternalPackageException("El paquete supera 15 MB. Ajusta los archivos antes de enviarlo."); await buffer.WriteAsync(chunk.AsMemory(0, count), ct); }
                var data = buffer.ToArray();
                if (data.LongLength != f.Size || !Convert.ToHexString(SHA256.HashData(data)).Equals(f.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new ExternalPackageException("Un archivo no coincide con su original guardado. Revisa el paquete documental.");
                attachments.Add(new(f.Name, f.ContentType, data));
            }
            catch (IOException) { throw new ExternalPackageException("No se pudo leer un archivo del paquete. No se enviaron adjuntos parciales."); }
        }
        var html = new StringBuilder($"<html><body style='margin:0;background:#f4f5f7;font-family:Arial,sans-serif;color:#24303d'><table role='presentation' width='100%' cellspacing='0' cellpadding='0'><tr><td align='center' style='padding:28px 12px'><table role='presentation' width='680' style='max-width:100%;background:white;border:1px solid #e6e8ec;border-radius:16px' cellspacing='0' cellpadding='0'><tr><td style='padding:28px;border-top:6px solid #ff781f'><img src='cid:portal-logo' alt='Libre Expresión' width='210'><p style='color:#d65112;font-size:12px;letter-spacing:2px'>PRODUCCIÓN EXTERNA</p><h1 style='font-size:27px;margin:10px 0'>Orden {E(snapshot.Code)}</h1><p>Estimado proveedor: adjuntamos la orden aprobada y su paquete documental completo para producción.</p><p style='padding:14px;background:#fff2e8;border-radius:10px'><strong>Destino:</strong> {E(recipient)}<br><strong>Pedido:</strong> {E(snapshot.Commercial.CustomerOrderNumber)}<br><strong>Entrega:</strong> {E(Value(snapshot.Commercial.DeliveryDate))}</p></td></tr>");
        var plain = new StringBuilder($"Orden de producción {snapshot.Code}\nDestino: {recipient}\n");
        foreach (var section in Sections(snapshot))
        {
            html.Append($"<tr><td style='padding:4px 28px 22px'><h2 style='font-size:17px;color:#d65112;border-bottom:1px solid #f0e5de;padding-bottom:10px'>{E(section.Section)}</h2><table width='100%' cellpadding='9' cellspacing='0' style='border-collapse:collapse;font-size:13px'>"); plain.AppendLine().AppendLine(section.Section);
            foreach (var field in section.Rows) { html.Append($"<tr><th align='left' valign='top' width='37%' style='border-bottom:1px solid #edf0f3;color:#687583;font-weight:normal'>{E(field.Label)}</th><td valign='top' style='border-bottom:1px solid #edf0f3;word-break:break-word;white-space:pre-wrap'>{E(field.Value)}</td></tr>"); plain.AppendLine(field.Label + ": " + field.Value); }
            html.Append("</table></td></tr>");
        }
        html.Append("<tr><td style='padding:24px 28px;background:#fff5ed'><strong>Archivos listos para descargar</strong><p>La OP completa en PDF y Excel, con los datos aprobados, y los documentos aplicables van adjuntos a este correo. No necesitas una cuenta del portal para abrirlos.</p><p style='font-size:12px;color:#687583'>Libre Expresión · Paquete documental aprobado. Conserva este correo como referencia.</p></td></tr></table></td></tr></table></body></html>");
        plain.AppendLine().AppendLine("La OP completa en PDF y Excel, con los datos aprobados, y los documentos aplicables van adjuntos a este correo.");
        var recipients = recipient.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        return new(recipients[0], Subject(snapshot), html.ToString(), plain.ToString())
        { AdditionalTo = recipients.Skip(1).ToArray(), Attachments = attachments, MessageId = $"external-{deliveryId:N}@portal.libre-expresion.invalid" };
    }
}
