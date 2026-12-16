using System.Globalization;
using System.Text;

namespace Portal.Application.Financial.Commissions;

public sealed record CommissionFile(Guid Id, string Name, string Hash, string[] Kinds);
public sealed record CommissionOrigin(Guid FileId, string Sheet, int Row)
{
    public string Key => $"{FileId:N}:{Sheet}:{Row}";
}

public sealed record CommissionSale(CommissionOrigin Origin, DateOnly Day, string Type, string Number,
    string Company, string Customer, string Nit, string Project, string Account, decimal Debits, decimal Credits);
public sealed record CommissionInvoiceInfo(CommissionOrigin Origin, int Year, string Number, string Advisor,
    string Line, string Customer, string Nit);
public sealed record CommissionReceipt(CommissionOrigin Origin, string Advisor, string Invoice, string Receipt,
    DateOnly Invoiced, DateOnly Due, int Term, DateOnly Collected, decimal Sale, decimal Amount, decimal? InvoiceTotal,
    string Customer, string InvoiceDetail, string ReceiptDetail, decimal? Tax = null, bool? Credit = null)
{
    public string InvoiceKey => $"{Invoiced:yyyy-MM-dd}:{CommissionText.Number(Invoice)}";
}
public sealed record CommissionCommercialSale(CommissionOrigin Origin, DateOnly Day, string Advisor, decimal Amount);
public sealed record CommissionSourceIssue(CommissionOrigin Origin, string Description);
public sealed record CommissionInputs(CommissionFile[] Files, CommissionSale[] Sales, CommissionInvoiceInfo[] Invoices,
    CommissionReceipt[] Receipts, CommissionCommercialSale[] CommercialSales, CommissionSourceIssue[] Issues)
{
    public static CommissionInputs Empty { get; } = new([], [], [], [], [], []);
    public bool Complete => new[] { "cuenta4", "com003", "costos" }.All(kind => Files.Any(file => file.Kinds.Contains(kind)));
}

public sealed record CommissionBand(string Line, bool Credit, int Minimum, decimal OnTime, decimal Early,
    decimal Late, decimal Final);
public sealed record CommissionAdvisor(string Name, string[] Aliases, decimal Target, bool Chief, CommissionBand[] Bands);
public sealed record CommissionSettings(CommissionAdvisor[] Advisors);
public sealed record CommissionReview(string Key, string Kind, string Label, string Detail, CommissionOrigin[] Origins,
    bool Blocking, CommissionDecision? Decision);
public sealed record CommissionDecision(string Key, string Action, string Reason, string? Advisor = null,
    string? Line = null, decimal? Receivable = null, decimal? AdjustedCollection = null, DateOnly? SettledOn = null, bool? Credit = null);
public sealed record CommissionAdvisorTotal(string Advisor, decimal Sales, decimal? CommercialSales, decimal? Target,
    decimal? Attainment, decimal Collections, decimal Commission, decimal ChiefCommission);
public sealed record CommissionSaleDetail(CommissionSale Sale, string? Advisor, string? Line, string State);
public sealed record CommissionLine(string InvoiceKey, string Invoice, string Customer, string? Nit, string? Advisor,
    string? Line, DateOnly Issued, DateOnly Due, DateOnly? PaidOn, int Term, bool? Credit, int? DaysLate, decimal Sale, decimal? Tax,
    decimal Collected, decimal? Receivable, decimal? Balance, decimal? Attainment, decimal? Rate,
    decimal Commission, decimal ChiefCommission, string State, string? Rule, CommissionReceipt[] Receipts);
public sealed record CommissionCalculation(CommissionAdvisorTotal[] Totals, CommissionSaleDetail[] Sales,
    CommissionLine[] Lines, CommissionReview[] Reviews, string[] Claims, CommissionFile[] Sources)
{
    public bool Ready => Reviews.All(review => !review.Blocking);
}

public sealed record CommissionEvent(DateTimeOffset At, Guid Actor, string Action, string? Detail, CommissionSettings? RulesBefore = null, CommissionSettings? RulesAfter = null);
public sealed record CommissionData(CommissionInputs Inputs, CommissionSettings Settings, CommissionDecision[] Decisions,
    CommissionCalculation? Calculation, CommissionEvent[] History)
{
    public static CommissionData Empty { get; } = new(CommissionInputs.Empty, new([]), [], null, []);
}
public sealed record CommissionView(DateOnly Month, Guid Version, string Status, CommissionFile[] Files, bool Complete,
    CommissionSettings Settings, CommissionCalculation? Calculation, CommissionEvent[] History);
public sealed record CommissionUploadPreview(DateOnly Month, Guid Version, string Status, bool Exists, string Fingerprint,
    DateOnly FirstDay, DateOnly LastDay, int SalesCount, int ReceiptCount);
public sealed record CommissionRecipient(Guid UserId, string Name, string Advisor, bool Delivered);
public sealed record CommissionDeliveryRequest(Guid Version, Guid[] Recipients);
public sealed record CommissionDeliveryNotice(Guid Id, DateOnly Month, DateTimeOffset SentAt, bool Read);
public sealed record CommissionPersonalSummary(string Advisor, decimal Sales, decimal? CommercialSales, decimal? Target,
    decimal? Attainment, decimal Collections, decimal Commission);
public sealed record CommissionPersonalInvoice(string Invoice, string Customer, string? Line, DateOnly? PaidOn,
    decimal Collected, decimal? Rate, decimal Commission, string State);
public sealed record CommissionPersonalSale(string Document, DateOnly Day, string Customer, string? Line, decimal Net, string State);
public sealed record CommissionPersonalResult(DateOnly Month, CommissionPersonalSummary Summary, CommissionBand[] Bands,
    CommissionPersonalInvoice[] Invoices, CommissionPersonalSale[] Sales);
public sealed record CommissionChange(Guid Version, string? Reason);
public sealed record CommissionRulesChange(Guid Version, CommissionSettings Settings);
public sealed record CommissionDecisionChange(Guid Version, CommissionDecision Decision);
public sealed class CommissionException(string message, int status = 400) : Exception(message)
{
    public int Status { get; } = status;
}
public static class CommissionText
{
    public static string Key(string? text)
    {
        var normalized = (text ?? "").Normalize(NormalizationForm.FormD);
        var plain = normalized.Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark);
        return string.Join(' ', new string(plain.ToArray()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .ToUpperInvariant();
    }

    public static string Number(string value)
    {
        var normalized = Key(value);
        return normalized.StartsWith("FE01", StringComparison.Ordinal) && normalized.Length > 4
            ? normalized[4..].TrimStart(' ', '-') : normalized;
    }
}
