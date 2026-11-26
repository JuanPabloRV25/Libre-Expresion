using System.Collections.Concurrent;
using Portal.Application.Notifications;

namespace Portal.IntegrationTests;

public sealed class TestEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> messages = new();

    public bool ShouldFail { get; set; }
    public Exception? Failure { get; set; }
    public Func<CancellationToken, Task>? BeforeSend { get; set; }

    public IReadOnlyCollection<EmailMessage> Messages => messages.ToArray();

    public async Task SendAsync(
        EmailMessage message,
        CancellationToken cancellationToken = default)
    {
        if (BeforeSend is not null) await BeforeSend(cancellationToken);
        if (Failure is not null) throw Failure;
        if (ShouldFail)
        {
            throw new InvalidOperationException("Controlled SMTP failure.");
        }

        messages.Enqueue(message);

    }
}
