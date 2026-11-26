namespace Portal.Application.Notifications;

public sealed record EmailMessage(
    string To,
    string Subject,
    string HtmlBody,
    string TextBody)
{
    public IReadOnlyList<string> AdditionalTo { get; init; } = [];
    public IReadOnlyList<string> Cc { get; init; } = [];
    public IReadOnlyList<EmailAttachment> Attachments { get; init; } = [];
    public string? MessageId { get; init; }
}

public sealed record EmailAttachment(string FileName, string ContentType, byte[] Bytes);
