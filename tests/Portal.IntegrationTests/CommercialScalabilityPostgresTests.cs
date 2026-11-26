using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Portal.Application.Commercial.Reports;
using Portal.Domain.Commercial.ProductionOrders;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.IntegrationTests;

public sealed partial class CommercialProductionOrderEndpointsTests
{
    private sealed class ScalabilityThreadPoolSampler : IDisposable
    {
        private readonly ManualResetEventSlim stop = new();
        private readonly Thread sampler;
        private readonly int minimumWorkerThreads;
        private readonly int minimumCompletionPortThreads;
        private readonly long completedBefore = ThreadPool.CompletedWorkItemCount;
        private long completedAfter;
        private int sampleCount;
        private int maximumThreadCount;
        private long maximumPendingWorkItems;
        private long previousSample;
        private double maximumSamplingGapMilliseconds;

        public ScalabilityThreadPoolSampler()
        {
            ThreadPool.GetMinThreads(out minimumWorkerThreads, out minimumCompletionPortThreads);
            Sample();
            // A pool timer/task could itself be delayed by pool starvation and
            // miss the queue. This observer uses its own OS thread instead.
            sampler = new Thread(() => { while (!stop.Wait(25)) Sample(); })
                { IsBackground = true, Name = "Synthetic scalability pool sampler" };
            sampler.Start();
        }

        private void Sample()
        {
            var now = Stopwatch.GetTimestamp();
            if (previousSample != 0)
                maximumSamplingGapMilliseconds = Math.Max(maximumSamplingGapMilliseconds, Stopwatch.GetElapsedTime(previousSample, now).TotalMilliseconds);
            previousSample = now;
            maximumThreadCount = Math.Max(maximumThreadCount, ThreadPool.ThreadCount);
            maximumPendingWorkItems = Math.Max(maximumPendingWorkItems, ThreadPool.PendingWorkItemCount);
            sampleCount++;
        }

        public void Stop() { stop.Set(); sampler.Join(); Sample(); completedAfter = ThreadPool.CompletedWorkItemCount; }

        public object Snapshot() => new
        {
            minimumWorkerThreads, minimumCompletionPortThreads, maximumThreadCount, maximumPendingWorkItems,
            completedBefore, completedAfter, sampleCount, maximumSamplingGapMilliseconds,
            sampleIntervalMilliseconds = 25,
            scope = "Observed process-wide pool shared by TestServer and load driver; sampled maxima can miss shorter peaks."
        };

        public void Dispose() { stop.Set(); sampler.Join(); stop.Dispose(); }
    }

    private sealed class ScalabilityPostgresFactAttribute : FactAttribute
    {
        public ScalabilityPostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PORTAL_SCALABILITY_POSTGRES_CONNECTION")))
                Skip = "Requires the dedicated portal_scalability_tests database with synthetic data only.";
        }
    }

    [ScalabilityPostgresFact]
    [Trait("Category", "PostgresScalability")]
    public async Task Twenty_five_authenticated_sessions_page_while_OP_job_and_outbox_preserve_invariants()
    {
        var connection = Environment.GetEnvironmentVariable("PORTAL_SCALABILITY_POSTGRES_CONNECTION")!;
        if (new NpgsqlConnectionStringBuilder(connection).Database != "portal_scalability_tests")
            throw new InvalidOperationException("This destructive synthetic fixture only permits portal_scalability_tests.");
        var rowCount = int.TryParse(Environment.GetEnvironmentVariable("PORTAL_SCALABILITY_ROWS"), out var requested) ? requested : 501;
        if (rowCount is < 501 or > 20_000) throw new InvalidOperationException("Use between 501 and 20000 synthetic records.");
        const int sessions = 25;
        const int requestsPerSession = 4;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        await using var factory = new PortalApiFactory(postgresConnectionString: connection,
            disableCommercialOutboxWorker: true, disableReportJobWorker: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureDeletedAsync(ct); await db.Database.MigrateAsync(ct);
            Assert.False(db.Database.HasPendingModelChanges());
        }
        var admin = await SeedSuperadminAsync(factory);
        var pagingIndexEnabled = string.Equals(Environment.GetEnvironmentVariable("PORTAL_SCALABILITY_PAGING_INDEX"), "true", StringComparison.OrdinalIgnoreCase);
        var orderId = await SeedScalabilityFixtureAsync(factory, admin.Id, rowCount, pagingIndexEnabled, ct);
        await SeedNotificationBatchAsync(factory, admin.Id, 5);
        var beforeHash = await ScalabilityPayloadFingerprintAsync(factory, ct);
        using var control = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(control, admin.Document)).StatusCode);
        using var metricsBefore = await control.GetFromJsonAsync<JsonDocument>("/api/operations/metrics", ct);
        var runtimeBefore = metricsBefore!.RootElement.GetProperty("runtime").Clone();
        var accepted = await SendWithCsrfAsync(control, HttpMethod.Post, "/api/commercial/report-jobs/export",
            new CreateReportExportJobRequest("ops-export", Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var job = (await accepted.Content.ReadFromJsonAsync<ReportJobDto>(ct))!;
        var plans = await ScalabilityExplainAsync(factory, rowCount, ct);
        var clients = Enumerable.Range(0, sessions).Select(_ => factory.CreateClient(
            new WebApplicationFactoryClientOptions { HandleCookies = true })).ToArray();
        try
        {
            // Distinct cookie sessions use one synthetic authorized account.
            // Login setup is excluded from the measured query interval.
            await Task.WhenAll(clients.Select(async client =>
                Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, admin.Document)).StatusCode)));
            var samples = new ConcurrentBag<(string Route, double Milliseconds, int Status)>();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var inFlight = 0; var maxInFlight = 0;
            var readers = clients.Select((client, index) => Task.Run(async () =>
            {
                await start.Task;
                for (var iteration = 0; iteration < requestsPerSession; iteration++)
                {
                    var route = iteration % 3 == 0 ? "/api/commercial/reports/ops/page"
                        : iteration % 3 == 1 ? "/api/commercial/production-orders/page" : "/api/commercial/reports/page";
                    var page = route.EndsWith("/ops/page", StringComparison.Ordinal) ? index % Math.Max(1, rowCount / 5) + 1 : 1;
                    var active = Interlocked.Increment(ref inFlight);
                    int observed;
                    do { observed = Volatile.Read(ref maxInFlight); }
                    while (active > observed && Interlocked.CompareExchange(ref maxInFlight, active, observed) != observed);
                    var measured = Stopwatch.GetTimestamp();
                    try
                    {
                        using var response = await client.GetAsync($"{route}?page={page}&pageSize=5", ct);
                        var body = await response.Content.ReadAsByteArrayAsync(ct);
                        samples.Add((route, Stopwatch.GetElapsedTime(measured).TotalMilliseconds, (int)response.StatusCode));
                        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                        using var document = JsonDocument.Parse(body);
                        Assert.InRange(document.RootElement.GetProperty("items").GetArrayLength(), 0, 5);
                        if (route.EndsWith("/ops/page", StringComparison.Ordinal))
                            Assert.InRange(document.RootElement.GetProperty("totalCount").GetInt32(), rowCount, rowCount + 1);
                    }
                    finally { Interlocked.Decrement(ref inFlight); }
                }
            }, ct)).ToArray();
            var workSamples = new ConcurrentBag<(string Name, double Milliseconds)>();
            var jobTask = Task.Run(async () =>
            {
                await start.Task; var measured = Stopwatch.GetTimestamp();
                Assert.True(await RunReportJob(factory));
                workSamples.Add(("ops-export-job", Stopwatch.GetElapsedTime(measured).TotalMilliseconds));
            }, ct);
            var mailTask = Task.Run(async () =>
            {
                await start.Task; var measured = Stopwatch.GetTimestamp();
                Assert.Equal(5, await CreateReviewWorker(factory).ProcessBatchAsync(ct));
                workSamples.Add(("outbox-five", Stopwatch.GetElapsedTime(measured).TotalMilliseconds));
            }, ct);
            var opTask = Task.Run(async () =>
            {
                await start.Task; var measured = Stopwatch.GetTimestamp();
                using var response = await SendWithCsrfAsync(control, HttpMethod.Post,
                    $"/api/commercial/production-orders/{orderId}/submit", new { version = 1, customerOrderNumber = "SYN-APPROVED", supplierEmail = "supplier@example.test", requestKey = Guid.NewGuid() });
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                workSamples.Add(("approve-op", Stopwatch.GetElapsedTime(measured).TotalMilliseconds));
            }, ct);
            var memoryBefore = GC.GetTotalMemory(false);
            var cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
            using var poolSampler = new ScalabilityThreadPoolSampler();
            var elapsed = Stopwatch.StartNew(); start.SetResult();
            try { await Task.WhenAll(readers.Append(jobTask).Append(mailTask).Append(opTask)); }
            finally { elapsed.Stop(); poolSampler.Stop(); }
            var cpuMilliseconds = (Process.GetCurrentProcess().TotalProcessorTime - cpuBefore).TotalMilliseconds;
            var afterHash = await ScalabilityPayloadFingerprintAsync(factory, ct);
            Assert.Equal(beforeHash, afterHash);
            using var metricsAfter = await control.GetFromJsonAsync<JsonDocument>("/api/operations/metrics", ct);
            var runtimeAfter = metricsAfter!.RootElement.GetProperty("runtime").Clone();
            ThreadPool.GetMinThreads(out var actualMinimumWorkers, out _);
            Assert.Equal(actualMinimumWorkers, runtimeBefore.GetProperty("minimumWorkerThreads").GetInt32());
            Assert.Equal(actualMinimumWorkers, runtimeAfter.GetProperty("minimumWorkerThreads").GetInt32());
            Assert.True(runtimeAfter.GetProperty("threadPoolThreadCount").GetInt32() > 0);
            Assert.True(runtimeAfter.GetProperty("pendingWorkItems").GetInt64() >= 0);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                Assert.Equal(rowCount + 1, await db.OpReportRecords.CountAsync(ct));
                Assert.False(await db.OpReportRecords.AnyAsync(record => record.ProjectionVersion != 1, ct));
                var order = await db.ProductionOrders.SingleAsync(order => order.Id == orderId, ct);
                Assert.Equal(ProductionOrderStatus.ExternalDeliveryPending, order.Status); Assert.Equal(2, order.Version);
                var capture = await db.OpReportRecords.SingleAsync(record => record.RegistryId == orderId, ct);
                Assert.Equal(1, capture.RegistryVersion); Assert.Equal("SYN-APPROVED", capture.Number);
                var completed = await db.Set<CommercialReportJob>().SingleAsync(row => row.Id == job.Id, ct);
                Assert.Equal("Completed", completed.Status); Assert.NotEmpty(completed.ResultContent!);
                Assert.Equal(5, await db.CommercialNotificationOutbox.CountAsync(row => row.Status == CommercialOutboxStatus.Sent, ct));
            }
            var evidence = new
            {
                scenario = "Synthetic PostgreSQL smoke; not NFR 25 sessions / 15 minutes acceptance",
                measuredAt = DateTimeOffset.UtcNow, syntheticRecords = rowCount, authenticatedSessions = sessions,
                pagingIndexEnabled,
                accountCount = 1, requestsPerSession, requests = samples.Count, maxObservedInFlight = maxInFlight,
                elapsedMilliseconds = elapsed.Elapsed.TotalMilliseconds,
                managedBytesBefore = memoryBefore, managedBytesAfter = GC.GetTotalMemory(false),
                processWorkingSetBytes = Process.GetCurrentProcess().WorkingSet64,
                processCpuMilliseconds = cpuMilliseconds, processorCount = Environment.ProcessorCount,
                threadPool = poolSampler.Snapshot(),
                runtimeMinimumWorkerThreadsConfigured = factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["Runtime:MinimumWorkerThreads"],
                operationsRuntimeBefore = runtimeBefore, operationsRuntimeAfter = runtimeAfter,
                routes = samples.GroupBy(sample => sample.Route).OrderBy(group => group.Key).Select(group =>
                {
                    var ordered = group.Select(sample => sample.Milliseconds).Order().ToArray();
                    return new { route = group.Key, count = ordered.Length, errors5xx = group.Count(sample => sample.Status >= 500),
                        p50Milliseconds = ordered[(int)Math.Ceiling(ordered.Length * .5) - 1],
                        p95Milliseconds = ordered[(int)Math.Ceiling(ordered.Length * .95) - 1] };
                }).ToArray(),
                work = workSamples.Select(sample => new { name = sample.Name, milliseconds = sample.Milliseconds }).ToArray(),
                preservation = new { registerJsonBefore = beforeHash, registerJsonAfter = afterHash, passed = true }, plans,
                limitations = "In-process TestServer, one account, short run; excludes public TLS/proxy, representative hardware, long-term accumulation, 15-minute soak and RPO/RTO."
            };
            var path = Environment.GetEnvironmentVariable("PORTAL_SCALABILITY_RESULT_PATH")
                ?? Path.Combine(Path.GetTempPath(), $"portal-scalability-smoke-{rowCount}.json");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }), ct);
            Console.WriteLine($"Synthetic scalability evidence: {path}");
        }
        finally { foreach (var client in clients) client.Dispose(); }
    }

    private static async Task<Guid> SeedScalabilityFixtureAsync(PortalApiFactory factory, Guid owner, int count, bool pagingIndexEnabled, CancellationToken ct)
    {
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var now = DateTimeOffset.UtcNow;
        for (var offset = 0; offset < count; offset += 500)
        {
            foreach (var index in Enumerable.Range(offset, Math.Min(500, count - offset)))
            {
                var id = Guid.NewGuid(); var cells = Enumerable.Repeat("", 21).ToArray(); cells[0] = $"SYN-{index:D7}";
                cells[5] = $"Cliente ficticio {index % 100}"; cells[6] = $"Referencia ficticia {index / 4}"; cells[9] = "Producto ficticio";
                db.Add(new ProductionOrderReportRecord
                {
                    Id = id, Number = cells[0], Client = cells[5], Product = cells[9], CapturedByUserId = owner,
                    CapturedAt = now.AddSeconds(index - count), DataJson = JsonSerializer.Serialize(new OpRecordData { Cells = cells, RegistryId = id })
                });
            }
            await db.SaveChangesAsync(ct); db.ChangeTracker.Clear();
        }
        var order = new ProductionOrder
        {
            Id = Guid.NewGuid(), Consecutive = 50000, OperationGroupId = Guid.NewGuid(), CommercialOwnerUserId = owner,
            CreatedByUserId = owner, LastUpdatedByUserId = owner, CurrentAssigneeUserId = owner, ReviewOwnerUserId = owner,
            Status = ProductionOrderStatus.PendingCommercialReview, CreatedAt = now, UpdatedAt = now,
            ClientName = "Cliente ficticio", ProductName = "Producto ficticio", Quantity = 1, UnitValue = 1,
            WorkType = CommercialWorkType.New, DeliveryDate = new DateOnly(2026, 10, 30)
        };
        db.Add(order); await db.SaveChangesAsync(ct);
        await CompleteDocumentChecklistAsync(factory, order.Id);
        if (pagingIndexEnabled)
        {
            // Isolated benchmark only: never a runtime schema change or an
            // alternative to a reviewed migration. The fixture guard above also
            // protects its destructive reset; recheck before this optional DDL.
            if (db.Database.GetDbConnection().Database != "portal_scalability_tests")
                throw new InvalidOperationException("The benchmark index only permits portal_scalability_tests.");
            const string index = """
                CREATE INDEX "IX_OpRecords_CurrentPage_Benchmark"
                ON "CommercialOpReportRecords" (("SourceId" IS NOT NULL), "SourceId",
                    ("SourceRow" IS NOT NULL), "SourceRow", "CapturedAt", "Id")
                INCLUDE ("RegistryId", "RegistryVersion", "OrderVersion")
                WHERE "ProjectionVersion" = 1 AND "SupersededById" IS NULL
                """;
            await db.Database.ExecuteSqlRawAsync(index, ct);
        }
        await db.Database.ExecuteSqlRawAsync("ANALYZE \"CommercialOpReportRecords\"", ct);
        return order.Id;
    }

    private static async Task<string> ScalabilityPayloadFingerprintAsync(PortalApiFactory factory, CancellationToken ct)
    {
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await foreach (var row in db.OpReportRecords.AsNoTracking().Where(row => row.ProductionOrderId == null)
            .OrderBy(row => row.Id).Select(row => new { row.Id, row.DataJson }).AsAsyncEnumerable().WithCancellation(ct))
        { hash.AppendData(row.Id.ToByteArray()); hash.AppendData(Encoding.UTF8.GetBytes(row.DataJson)); }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task<object[]> ScalabilityExplainAsync(PortalApiFactory factory, int count, CancellationToken ct)
    {
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.OpenConnectionAsync(ct);
        var results = new List<object>();
        foreach (var offset in new[] { 0, count - 5 })
        {
            var query = OpRegisterProjectionQuery.PageCurrent(db, OpRegisterProjectionQuery.ProjectedCurrent(db), offset, 5);
            // Explain the actual parameterized EF page SQL, including its
            // HasValue sort expressions and bounded ID join, not an approximation.
            await using var command = query.CreateDbCommand();
            var statement = command.CommandText;
            command.CommandText = "EXPLAIN (ANALYZE, BUFFERS, FORMAT TEXT) " + statement;
            await using var reader = await command.ExecuteReaderAsync(ct); var lines = new List<string>();
            while (await reader.ReadAsync(ct)) lines.Add(reader.GetString(0));
            results.Add(new { offset, queryDescription = "Actual EF projected register page SQL; narrow ID page followed by payload join", statement, lines });
        }
        return results.ToArray();
    }
}
