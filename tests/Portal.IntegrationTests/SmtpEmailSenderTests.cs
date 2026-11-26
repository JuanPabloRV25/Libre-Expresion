using Microsoft.Extensions.Options;
using MailKit.Security;
using MimeKit;
using Portal.Infrastructure;
using Portal.Application.Notifications;
using Portal.Infrastructure.Notifications;

namespace Portal.IntegrationTests;

public sealed class SmtpEmailSenderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SMTP_multiple_recipients_use_one_DATA_and_rejection_never_sends_partial_package(bool rejectSecond)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var raw = new System.Text.StringBuilder();
        var envelope = new List<string>(); var dataCount = 0;
        var receiver = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(deadline.Token);
            await using var stream = socket.GetStream(); using var reader = new StreamReader(stream, leaveOpen: true);
            await using var writer = new StreamWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
            await writer.WriteLineAsync("220 fixture.example.test ESMTP");
            while (await reader.ReadLineAsync(deadline.Token) is { } command)
            {
                if (command.StartsWith("RCPT TO:")) envelope.Add(command);
                if (rejectSecond && command.StartsWith("RCPT TO:") && command.Contains("second@example.test"))
                { await writer.WriteLineAsync("550 Synthetic recipient rejected"); continue; }
                if (command == "QUIT") break; // Server drops after accepting DATA.
                if (command == "DATA")
                {
                    dataCount++;
                    await writer.WriteLineAsync("354 Continue");
                    while (await reader.ReadLineAsync(deadline.Token) is { } line && line != ".") raw.AppendLine(line.StartsWith("..") ? line[1..] : line);
                    await writer.WriteLineAsync("250 Queued synthetic message");
                }
                else await writer.WriteLineAsync("250 fixture.example.test");
            }
        }, deadline.Token);
        var options = new EmailOptions { Enabled = true, Host = "127.0.0.1", Port = port,
            FromName = "Portal de prueba", FromAddress = "portal@example.test" };
        var sender = new SmtpEmailSender(Options.Create(options));
        var message = new EmailMessage("supplier@example.test", "OP ficticia", "<p>Completa</p>", "Completa")
        { AdditionalTo = ["second@example.test", "third@example.test"], Attachments = [new("original.txt", "text/plain", [1, 2, 3])] };
        if (rejectSecond) await Assert.ThrowsAsync<MailKit.Net.Smtp.SmtpCommandException>(() => sender.SendAsync(message, deadline.Token));
        else await sender.SendAsync(message, deadline.Token);
        await receiver;
        if (rejectSecond) { Assert.Equal(0, dataCount); Assert.Equal("", raw.ToString()); return; }
        using var parsed = MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(raw.ToString())));
        Assert.Equal(new[] { "supplier@example.test", "second@example.test", "third@example.test" }, parsed.To.Mailboxes.Select(m => m.Address));
        Assert.Equal(3, envelope.Count); Assert.Equal(1, dataCount);
        Assert.Single(parsed.Attachments);
    }

    [Fact]
    public void Mime_message_uses_configured_sender_and_requested_recipient()
    {
        var settings = new EmailOptions
        {
            Enabled = true,
            Host = "smtp.example.test",
            Port = 1025,
            FromName = "Portal Libre Expresión",
            FromAddress = "notificaciones@libreexpresion.test",
            PortalBaseUrl = "http://127.0.0.1:5173",
            EnvironmentLabel = "DESARROLLO",
        };
        var message = new EmailMessage(
            "usuario.prueba@libreexpresion.test",
            "Asunto",
            "<p>HTML</p>",
            "Texto");

        var mimeMessage = SmtpEmailSender.BuildMimeMessage(message, settings);

        Assert.Equal("Portal Libre Expresión", mimeMessage.From.Mailboxes.Single().Name);
        Assert.Equal("notificaciones@libreexpresion.test", mimeMessage.From.Mailboxes.Single().Address);
        Assert.Equal(message.To, mimeMessage.To.Mailboxes.Single().Address);
        Assert.Contains("HTML", mimeMessage.HtmlBody);
        Assert.Equal("Texto", mimeMessage.TextBody);
    }

    [Fact]
    public void Mime_message_adds_each_additional_destination_to_the_same_envelope()
    {
        var message = new EmailMessage("supplier@example.test", "OP", "<p>OP</p>", "OP")
        { AdditionalTo = ["second@example.test", "third@example.test", "fourth@example.test"] };
        var mime = SmtpEmailSender.BuildMimeMessage(message, ValidEmailOptions());
        Assert.Equal(new[] { message.To, "second@example.test", "third@example.test", "fourth@example.test" }, mime.To.Mailboxes.Select(m => m.Address));
        Assert.Empty(mime.Cc); Assert.Empty(mime.Bcc);
    }

    [Fact]
    public void Mime_message_embeds_the_portal_logo_when_template_uses_its_content_id()
    {
        var message = new EmailMessage(
            "usuario.prueba@libreexpresion.test",
            "Asunto",
            "<html><body><img src=\"cid:portal-logo\"></body></html>",
            "Texto");

        var mimeMessage = SmtpEmailSender.BuildMimeMessage(message, ValidEmailOptions());
        var logo = mimeMessage.BodyParts
            .OfType<MimePart>()
            .Single(part => part.ContentId == "portal-logo");

        Assert.Equal("image/png", logo.ContentType.MimeType);
        Assert.Equal(ContentDisposition.Inline, logo.ContentDisposition?.Disposition);
    }

    [Fact]
    public void Mime_preserves_downloadable_original_bytes_and_stable_message_id()
    {
        var bytes = new byte[] { 0, 1, 2, 100, 255 };
        var source = new EmailMessage("supplier@example.test", "OP ficticia", "<p>Adjuntos</p>", "Adjuntos")
        { MessageId = "external-synthetic@example.test", Attachments = [new("01_cotización.pdf", "application/pdf", bytes)] };
        var mime = SmtpEmailSender.BuildMimeMessage(source, ValidEmailOptions());
        Assert.Equal(source.MessageId, mime.MessageId);
        var attachment = Assert.IsType<MimePart>(Assert.Single(mime.Attachments));
        Assert.Equal("01_cotización.pdf", attachment.FileName);
        Assert.Equal("application/pdf", attachment.ContentType.MimeType);
        using var decoded = new MemoryStream(); Assert.NotNull(attachment.Content); attachment.Content.DecodeTo(decoded);
        Assert.Equal(bytes, decoded.ToArray());
    }

    [Fact]
    public void Socket_security_mode_uses_configuration_only()
    {
        Assert.Equal(
            SecureSocketOptions.None,
            SmtpEmailSender.ResolveSocketOptions(new EmailOptions()));
        Assert.Equal(
            SecureSocketOptions.StartTls,
            SmtpEmailSender.ResolveSocketOptions(new EmailOptions
            {
                UseTls = true,
            }));
        Assert.Equal(
            SecureSocketOptions.SslOnConnect,
            SmtpEmailSender.ResolveSocketOptions(new EmailOptions
            {
                UseSsl = true,
            }));
    }

    [Fact]
    public void Email_configuration_requires_encryption_when_credentials_are_present()
    {
        Assert.True(DependencyInjection.IsValidEmailConfiguration(
            ValidEmailOptions()));
        Assert.False(DependencyInjection.IsValidEmailConfiguration(
            ValidEmailOptions(
                username: "smtp-user",
                password: "smtp-password")));
        Assert.True(DependencyInjection.IsValidEmailConfiguration(
            ValidEmailOptions(
                useTls: true,
                username: "smtp-user",
                password: "smtp-password")));
        Assert.True(DependencyInjection.IsValidEmailConfiguration(
            ValidEmailOptions(
                useSsl: true,
                username: "smtp-user",
                password: "smtp-password")));
    }

    private static EmailOptions ValidEmailOptions(
        bool useTls = false,
        bool useSsl = false,
        string username = "",
        string password = "") => new()
        {
            Enabled = true,
            Host = "smtp.example.test",
            Port = 1025,
            UseTls = useTls,
            UseSsl = useSsl,
            Username = username,
            Password = password,
            FromName = "Portal Libre Expresión",
            FromAddress = "notificaciones@libreexpresion.test",
            PortalBaseUrl = "http://127.0.0.1:5173",
            EnvironmentLabel = "DESARROLLO",
        };
}
