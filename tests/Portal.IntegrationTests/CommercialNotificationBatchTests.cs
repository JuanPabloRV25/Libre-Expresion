using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Infrastructure.Commercial.ProductionOrders;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    [Fact]
    public async Task Notification_batch_drains_ten_due_messages_then_remaining_without_touching_future_retry()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var admin = await SeedSuperadminAsync(factory);
        await SeedNotificationBatchAsync(factory, admin.Id, 13, deferLast: true);
        var worker = CreateReviewWorker(factory); var before = factory.EmailSender.Messages.Count;
        Assert.Equal(10, await worker.ProcessBatchAsync(default));
        Assert.Equal(before + 10, factory.EmailSender.Messages.Count);
        Assert.Equal(2, await worker.ProcessBatchAsync(default));
        Assert.Equal(0, await worker.ProcessBatchAsync(default));
        Assert.Equal(before + 12, factory.EmailSender.Messages.Count);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(12, await db.CommercialNotificationOutbox.CountAsync(row => row.Status == CommercialOutboxStatus.Sent));
        var future = await db.CommercialNotificationOutbox.SingleAsync(row => row.Status == CommercialOutboxStatus.Pending);
        Assert.Equal(0, future.Attempts);
    }

    [Fact]
    public async Task Failing_SMTP_attempts_are_not_retried_again_inside_the_same_batch()
    {
        await using var factory = new PortalApiFactory(disableCommercialOutboxWorker: true);
        var admin = await SeedSuperadminAsync(factory); await SeedNotificationBatchAsync(factory, admin.Id, 2);
        factory.EmailSender.ShouldFail = true;
        Assert.Equal(2, await CreateReviewWorker(factory).ProcessBatchAsync(default));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var pending = await db.CommercialNotificationOutbox.ToArrayAsync();
        Assert.All(pending, row =>
        {
            Assert.Equal(CommercialOutboxStatus.Pending, row.Status); Assert.Equal(1, row.Attempts);
            Assert.True(row.NextAttemptAt > DateTimeOffset.UtcNow);
            Assert.Equal(nameof(InvalidOperationException), row.LastError);
        });
    }

    [ReportsPostgresFact]
    [Trait("Category", "PostgresReports")]
    public async Task PostgreSQL_notification_consumer_defers_when_another_consumer_owns_the_transaction_lock()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_TEST_POSTGRES_CONNECTION")!;
        if (new NpgsqlConnectionStringBuilder(connection).Database != "portal_plan003_tests")
            throw new InvalidOperationException("Only the dedicated portal_plan003_tests database may run this test.");
        await using var factory = new PortalApiFactory(postgresConnectionString: connection, disableCommercialOutboxWorker: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync();
        }
        var admin = await SeedSuperadminAsync(factory); await SeedNotificationBatchAsync(factory, admin.Id, 1);
        await using var owner = new NpgsqlConnection(connection); await owner.OpenAsync();
        await using var transaction = await owner.BeginTransactionAsync();
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key)", owner, transaction))
        { command.Parameters.AddWithValue("key", CommercialNotificationOutboxWorker.ConsumerLockKey); await command.ExecuteNonQueryAsync(); }
        var before = factory.EmailSender.Messages.Count;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.Equal(0, await CreateReviewWorker(factory).ProcessBatchAsync(timeout.Token));
        Assert.Equal(before, factory.EmailSender.Messages.Count);
        await transaction.RollbackAsync();
        Assert.Equal(1, await CreateReviewWorker(factory).ProcessBatchAsync(timeout.Token));
        Assert.Equal(before + 1, factory.EmailSender.Messages.Count);
    }

    private static async Task SeedNotificationBatchAsync(PortalApiFactory factory, Guid recipient, int count, bool deferLast = false)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < count; index++)
        {
            var order = new ProductionOrder
            {
                Id = Guid.NewGuid(), OperationGroupId = Guid.NewGuid(), Consecutive = index + 1,
                CreatedByUserId = recipient, LastUpdatedByUserId = recipient, CommercialOwnerUserId = recipient,
                CurrentAssigneeUserId = recipient, ReviewOwnerUserId = recipient, ReviewSubmittedAt = now,
                CreatedAt = now.AddMinutes(-count + index), UpdatedAt = now,
                Status = ProductionOrderStatus.PendingCommercialReview, ClientName = "Cliente ficticio"
            };
            db.Add(order); db.Add(new CommercialNotificationOutbox
            {
                Id = Guid.NewGuid(), ProductionOrderId = order.Id, RecipientUserId = recipient,
                NotificationType = "commercial-review-requested", CreatedAt = order.CreatedAt,
                NextAttemptAt = deferLast && index == count - 1 ? now.AddDays(1) : now.AddMinutes(-1),
                PayloadJson = JsonSerializer.Serialize(new { ActorUserId = recipient, OrderVersion = order.Version }),
                Status = CommercialOutboxStatus.Pending
            });
        }
        await db.SaveChangesAsync();
    }
}
