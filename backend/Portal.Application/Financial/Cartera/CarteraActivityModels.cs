using System.Security.Cryptography;
using System.Text.Json;

namespace Portal.Application.Financial.Cartera;

public sealed record CarteraPreparedEmail(Guid RequestId, string Target, string Subject, string Body, string Attachment,
    CarteraTotal Amounts, string[]? SavedRecipients = null);
public sealed record CarteraSendEmail(Guid RequestId, string? Nit, Guid? AdvisorId, string To, string? Copy,
    string Subject, string Body, string[]? Copies = null, string[]? AdditionalTo = null);
public sealed record CarteraMailAttachment(string Name, string Sha256);
public sealed record CarteraMailEntry(Guid Id, string Target, string To, string? Copy, string Subject, string Body,
    CarteraMailAttachment[] Attachments, string Status, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt,
    string[]? AdditionalTo = null);
public sealed record CarteraStatusChange(Guid? PreviousId, string Status, string? Note);
public sealed record CarteraStatusEntry(Guid Id, string Status, string? Note, DateTimeOffset RecordedAt);
public sealed record CarteraRowStatus(int RowId, string Status);
public sealed record CarteraMetricGroup(string Key, string Title, decimal Total, decimal Overdue, int Rows);
public sealed record CarteraMetrics(CarteraCutInfo Cut, CarteraTotal Amounts, int OverdueDocuments, int SentCommunications,
    CarteraMetricGroup[] Clients, CarteraMetricGroup[] Advisors);

public static class CarteraActivityRules
{
    public static readonly string[] Statuses = ["Sin gestión", "Contactado", "Compromiso de pago", "En revisión", "Cerrado"];

    public static string Key(CarteraRow row) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
        new[] { row.Company, row.DocumentClass, row.DocumentType, row.Number, row.Installment, row.Nit })));

    public static int CountOverdueDocuments(IEnumerable<CarteraRow> rows) => rows
        .Where(row => row.Age > 0)
        .GroupBy(Key)
        .Count(group => group.Sum(row => row.Overdue) > 0);
}
