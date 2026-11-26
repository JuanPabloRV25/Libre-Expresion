using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.Api.Operations;

public static class OperationsEndpoints
{
    public static IEndpointRouteBuilder MapOperationsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/operations/metrics", async (ApplicationDbContext db, RequestTelemetry telemetry, CancellationToken ct) =>
        {
            var pendingJobs = db.Set<CommercialReportJob>().AsNoTracking().Where(job => job.Status == "Pending" || job.Status == "Running");
            var pendingMail = db.CommercialNotificationOutbox.AsNoTracking().Where(mail => mail.Status == CommercialOutboxStatus.Pending);
            var process = Process.GetCurrentProcess();
            ThreadPool.GetMinThreads(out var minimumWorkerThreads, out var minimumCompletionPortThreads);
            return Results.Ok(new
            {
                measuredAt = DateTimeOffset.UtcNow,
                runtime = new
                {
                    workingSetBytes = process.WorkingSet64, managedBytes = GC.GetTotalMemory(false), processorCount = Environment.ProcessorCount,
                    minimumWorkerThreads, minimumCompletionPortThreads, threadPoolThreadCount = ThreadPool.ThreadCount,
                    pendingWorkItems = ThreadPool.PendingWorkItemCount, completedWorkItems = ThreadPool.CompletedWorkItemCount
                },
                requests = telemetry.Snapshot(),
                reportJobs = new
                {
                    pending = await pendingJobs.CountAsync(ct),
                    oldestPendingAt = await pendingJobs.MinAsync(job => (DateTimeOffset?)job.CreatedAt, ct),
                    failed = await db.Set<CommercialReportJob>().CountAsync(job => job.Status == "Failed", ct)
                },
                commercialMail = new
                {
                    pending = await pendingMail.CountAsync(ct),
                    oldestPendingAt = await pendingMail.MinAsync(mail => (DateTimeOffset?)mail.CreatedAt, ct),
                    failed = await db.CommercialNotificationOutbox.CountAsync(mail => mail.Status == CommercialOutboxStatus.Failed, ct)
                },
                projectionPending = await db.OpReportRecords.CountAsync(record => record.ProjectionVersion != 1, ct)
            });
        }).RequireAuthorization("audit.view");
        return endpoints;
    }
}
