using System.Text.Json;
using MailKit.Net.Smtp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Portal.Application.Notifications;
using Portal.Domain.Auditing;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Infrastructure.Notifications;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.ProductionOrders;

public sealed class ExternalProductionWorker(IServiceScopeFactory scopes, TimeProvider clock, IOptions<EmailOptions> options,
    ILogger<ExternalProductionWorker> logger) : BackgroundService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private const long LockKey = 746209021;
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProcessOneAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning("External delivery worker failed ({ExceptionType}).", ex.GetType().Name); }
            await Task.Delay(TimeSpan.FromSeconds(10), clock, stoppingToken);
        }
    }
    public async Task<bool> ProcessOneAsync(CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        using var scope = scopes.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var locked = false;
        try
        {
            if (db.Database.IsNpgsql())
            {
                await db.Database.OpenConnectionAsync(ct);
                locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({LockKey}) AS \"Value\"").SingleAsync(ct);
                if (!locked) return false;
            }
            // A process can die after SMTP acceptance. Never automatically resend
            // an interrupted attempt: its outcome requires a human check.
            var cutoff = clock.GetUtcNow().AddMinutes(-10);
            var item = await db.Set<ExternalProductionDelivery>().Where(d => d.Status == "Pending" || d.Status == "Sending" && d.AttemptStartedAt < cutoff)
                .OrderBy(d => d.CreatedAt).FirstOrDefaultAsync(ct);
            if (item is null) return false;
            var order = await db.ProductionOrders.SingleAsync(o => o.Id == item.ProductionOrderId, ct);
            if (item.Status == "Sending")
            {
                await Finish("Uncertain", "El proceso se interrumpió durante el envío. Verifica con el proveedor antes de reintentar."); return true;
            }
            if (item.RevisionNumber > order.RevisionNumber || item.RevisionNumber == order.RevisionNumber && order.Status != ProductionOrderStatus.ExternalDeliveryPending)
            { await Finish("Failed", "La orden ya no corresponde a este envío pendiente."); return true; }
            item.Status = "Sending"; item.Attempts++; item.AttemptStartedAt = clock.GetUtcNow(); item.Version++;
            await db.SaveChangesAsync(ct); // Commit before the external side effect.
            EmailMessage message;
            try
            {
                if (!options.Value.Enabled) throw new ExternalPackageException("El servicio de correo está deshabilitado.");
                var snapshot = JsonSerializer.Deserialize<ExternalOrderSnapshot>(item.SnapshotJson)!;
                snapshot = snapshot with { RequestedAt = snapshot.RequestedAt ?? order.CreatedAt };
                message = await scope.ServiceProvider.GetRequiredService<ExternalProductionPackage>().Message(snapshot, item.Recipient, item.Id, ct);
                var domain = new System.Net.Mail.MailAddress(options.Value.FromAddress).Host;
                message = message with { MessageId = $"external-{item.Id:N}@{domain}" };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                await Finish("Failed", ex is ExternalPackageException ? ex.Message : "No fue posible preparar el paquete completo. No se envió el correo."); return true;
            }
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60), clock);
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
                await scope.ServiceProvider.GetRequiredService<IEmailSender>().SendAsync(message, attempt.Token);
            }
            catch (SmtpCommandException)
            { await Finish("Failed", "El servidor de correo rechazó el mensaje. Revisa el destino y el tamaño del paquete antes de reintentar."); return true; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            { await Finish("Uncertain", "No se pudo confirmar la aceptación del correo. Verifica con el proveedor antes de reintentar para evitar duplicados."); return true; }
            await Finish("Sent", null); return true;

            async Task Finish(string status, string? error)
            {
                // The advisor may have opened a newer revision during the SMTP
                // effect. Lock/reload only for this short final write, never SMTP.
                await using var transaction = db.Database.IsNpgsql() ? await db.Database.BeginTransactionAsync(ct) : null;
                if (transaction is not null)
                    await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"CommercialProductionOrders\" WHERE \"Id\"={order.Id} FOR UPDATE", ct);
                await db.Entry(order).ReloadAsync(ct);
                var now = clock.GetUtcNow(); item.Status = status; item.LastError = error; item.Version++;
                if (status == "Sent") item.SentAt = now;
                if (order.RevisionNumber == item.RevisionNumber)
                {
                    if (status == "Sent") order.Status = ProductionOrderStatus.ExternalProduction;
                    order.Version++; order.UpdatedAt = now;
                }
                db.Add(new ProductionOrderStatusHistory { Id = Guid.NewGuid(), ProductionOrderId = order.Id, Status = order.Status,
                    ActorUserId = item.RequestedByUserId, OccurredAt = now,
                    Note = status == "Sent" ? $"Versión {item.RevisionNumber}. Correo aceptado por el servicio SMTP para {ExternalProductionPackage.DestinationSummary(item.Recipient)}. No implica confirmación de lectura o entrega en bandeja." : $"Versión {item.RevisionNumber}. Envío externo a {ExternalProductionPackage.DestinationSummary(item.Recipient)}: {error}" });
                db.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), ActorUserId = item.RequestedByUserId, Action = "commercial.production_order.external_delivery_" + status.ToLowerInvariant(),
                    EntityType = "ProductionOrder", EntityId = order.Id.ToString(), Result = status == "Sent" ? "success" : "failure", OccurredAt = now,
                    Metadata = JsonSerializer.Serialize(new { DeliveryId = item.Id, item.RevisionNumber, item.Recipient, item.Attempts, Status = status }) });
                await db.SaveChangesAsync(ct);
                if (transaction is not null) await transaction.CommitAsync(ct);
            }
        }
        finally
        {
            try
            {
                if (locked) { try { await db.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_unlock({LockKey})", CancellationToken.None); } catch { } }
                if (db.Database.IsNpgsql()) await db.Database.CloseConnectionAsync();
            }
            finally { Gate.Release(); }
        }
    }
}
