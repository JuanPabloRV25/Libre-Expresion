using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Application.Identity;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Reports;

public sealed class ReportJobWorker(IServiceScopeFactory scopes, IHttpContextAccessor contexts,
    TimeProvider clock, IOptions<ReportJobOptions> options, ILogger<ReportJobWorker> logger) : BackgroundService
{
    private static readonly SemaphoreSlim InMemoryGate = new(1, 1);
    private sealed class LeaseMonitor
    {
        internal Exception? Failure;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = false;
            try { worked = await ProcessNextAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { logger.LogError("Report job cycle failed: {ErrorType}", exception.GetType().Name); }
            if (!worked) await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(options.Value.PollSeconds, 1, 30)), clock, stoppingToken);
        }
    }

    internal async Task<bool> ProcessNextAsync(CancellationToken stoppingToken)
    {
        using var claimScope = scopes.CreateScope();
        var claimDb = claimScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var inMemory = !claimDb.Database.IsRelational();
        if (inMemory) await InMemoryGate.WaitAsync(stoppingToken);
        try
        {
            var now = clock.GetUtcNow();
            var candidates = claimDb.Set<CommercialReportJob>().Where(j =>
                (j.Status == "Pending" && !j.CancellationRequested && j.NextAttemptAt <= now)
                || (j.Status == "Running" && j.LeaseUntil < now));
            var id = await candidates.OrderBy(j => j.CreatedAt).ThenBy(j => j.Id).Select(j => (Guid?)j.Id).FirstOrDefaultAsync(stoppingToken);
            if (id is null) return false;
            var token = Guid.NewGuid();
            var until = now.AddSeconds(Math.Clamp(options.Value.LeaseSeconds, 30, 3600));
            if (!inMemory)
            {
                var claimed = await candidates.Where(j => j.Id == id.Value).ExecuteUpdateAsync(set => set
                    .SetProperty(j => j.Status, "Running").SetProperty(j => j.LeaseToken, token)
                    .SetProperty(j => j.LeaseUntil, until).SetProperty(j => j.UpdatedAt, now)
                    .SetProperty(j => j.Attempts, j => j.Attempts + 1), stoppingToken);
                if (claimed == 0) return true;
            }
            else
            {
                var candidate = await candidates.SingleAsync(j => j.Id == id.Value, stoppingToken);
                candidate.Status = "Running"; candidate.LeaseToken = token; candidate.LeaseUntil = until;
                candidate.UpdatedAt = now; candidate.Attempts++;
                await claimDb.SaveChangesAsync(stoppingToken);
            }
            await ExecuteJob(id.Value, token, stoppingToken);
            return true;
        }
        finally { if (inMemory) InMemoryGate.Release(); }
    }

    private async Task ExecuteJob(Guid id, Guid token, CancellationToken stoppingToken)
    {
        using var workScope = scopes.CreateScope();
        var services = workScope.ServiceProvider;
        var db = services.GetRequiredService<ApplicationDbContext>();
        var job = await db.Set<CommercialReportJob>().SingleAsync(j => j.Id == id, stoppingToken);
        if (job.LeaseToken != token || job.Status != "Running") return;
        if (job.CancellationRequested)
        {
            await FinalizeFailure(id, token, "Cancelled", null, false, stoppingToken);
            return;
        }
        using var execution = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        using var heartbeatStop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var leaseMonitor = new LeaseMonitor();
        var previousContext = contexts.HttpContext;
        Task? heartbeat = null;
        try
        {
            var activeRoles = JsonSerializer.Deserialize<Guid[]>(job.ActiveRolesJson);
            if (activeRoles is null || activeRoles.Length == 0 || activeRoles.Contains(Guid.Empty))
                throw new ReportValidationException("El contexto de acceso del trabajo no es válido. Inicia una nueva solicitud.", 403);
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, job.OwnerUserId.ToString()) };
            claims.AddRange(activeRoles.Distinct().Select(role => new Claim("portal:active_role", role.ToString())));
            contexts.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "PersistedReportJob")) };
            if (job.Attempts > options.Value.MaximumAttempts)
                throw new ReportValidationException("El proceso agotó sus intentos. Revisa el resultado antes de iniciar una nueva solicitud.");
            await Authorize(job, services, execution.Token);
            if (db.Database.IsRelational()) heartbeat = Heartbeat(id, token, execution, leaseMonitor, heartbeatStop.Token);
            await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(
                job.Kind.StartsWith("control-", StringComparison.Ordinal) ? System.Data.IsolationLevel.RepeatableRead : System.Data.IsolationLevel.ReadCommitted, execution.Token) : null;
            var reportService = services.GetRequiredService<ICommercialReportService>();
            switch (job.Kind)
            {
                case "control-prepare":
                    var controlPreview = await services.GetRequiredService<Portal.Application.Commercial.SalesControl.ISalesControlService>().Prepare(
                        JsonSerializer.Deserialize<Portal.Application.Commercial.SalesControl.ControlSelection>(job.InputContent, Portal.Application.Commercial.SalesControl.SalesControlEngine.Json)!, execution.Token);
                    job.ResultReportId = controlPreview.Id; job.Message = "Vista previa del control preparada. Revisa y confirma.";
                    break;
                case "control-apply":
                    var control = await services.GetRequiredService<Portal.Application.Commercial.SalesControl.ISalesControlService>().Apply(job.ReportId!.Value, job.ReportVersion!.Value, execution.Token);
                    job.ResultReportId = control.Id; job.Message = "Control actualizado. El seguimiento manual se conserva.";
                    break;
                case "control-export":
                    job.ResultContent = await services.GetRequiredService<Portal.Application.Commercial.SalesControl.ISalesControlService>().Export(job.ReportVersion!.Value, execution.Token);
                    job.ResultFileName = "CUADRO CONTROL DE VENTAS.xlsx";
                    break;
                case "trafico-infoprod":
                case "trafico-remisiones":
                case "trafico-ops":
                    var preview = await services.GetRequiredService<Portal.Application.Commercial.Trafico.ITraficoService>()
                        .Prepare(job.InputContent, job.OriginalFileName, job.Kind[8..], execution.Token);
                    job.ResultReportId = preview.Id; job.Message = "Vista previa de Tráfico preparada. Revisa y confirma la carga.";
                    break;
                case "trafico-apply":
                    var applied = await services.GetRequiredService<Portal.Application.Commercial.Trafico.ITraficoService>()
                        .Apply(job.ReportId!.Value, job.ReportVersion!.Value, execution.Token);
                    job.ResultReportId = applied.Id; job.Message = "Datos de Tráfico incorporados. El seguimiento manual se conserva.";
                    break;
                case "trafico-export":
                    job.ResultContent = await services.GetRequiredService<Portal.Application.Commercial.Trafico.ITraficoService>().Export(execution.Token);
                    job.ResultFileName = "TRAFICO.xlsx";
                    break;
                case "sales-prepare":
                    job.ResultReportId = (await reportService.Create(job.InputContent, job.OriginalFileName, execution.Token)).Id;
                    job.Message = "Informe preparado. Puedes consultar y revisar el resultado.";
                    break;
                case "rmfc-prepare":
                    job.ResultReportId = (await services.GetRequiredService<IRmfcReportService>()
                        .Create(job.InputContent, job.OriginalFileName, execution.Token)).Id;
                    job.Message = "Informe RMFC preparado.";
                    break;
                case "ops-import":
                    var import = await reportService.ImportOps(job.InputContent, job.OriginalFileName, execution.Token);
                    var details = JsonSerializer.SerializeToElement(import);
                    job.Message = details.TryGetProperty("message", out var message) ? message.GetString() : "Histórico incorporado.";
                    break;
                case "sales-export":
                    job.ResultContent = await reportService.Export(job.ReportId!.Value, job.ReportVersion!.Value, execution.Token);
                    job.ResultFileName = "VENTAS MES.xlsx";
                    break;
                case "sales-export-draft":
                    job.ResultContent = await reportService.ExportDraft(job.ReportId!.Value, job.ReportVersion!.Value, execution.Token);
                    job.ResultFileName = "BORRADOR - VENTAS MES.xlsx";
                    break;
                case "ops-export":
                    job.ResultContent = await reportService.ExportOps(execution.Token);
                    job.ResultFileName = "INFORME DE OPS.xlsx";
                    break;
                default: throw new ReportValidationException("El tipo de trabajo no es válido.");
            }
            if (job.ResultContent?.Length > options.Value.MaximumResultBytes)
                throw new ReportValidationException("El resultado supera el presupuesto de esta descarga. Reduce el alcance antes de repetirla.", 422);
            execution.Token.ThrowIfCancellationRequested();
            // Re-check with a fresh scoped cache after lengthy computation.
            using (var validation = scopes.CreateScope()) await Authorize(job, validation.ServiceProvider, execution.Token);
            job.Status = "Completed"; job.UpdatedAt = clock.GetUtcNow(); job.LeaseUntil = null;
            job.InputContent = []; job.Error = null;
            services.GetRequiredService<ReportJobService>().Audit(job, "commercial.report_job.completed", new { job.Kind, job.ResultReportId });
            // Business writes and publication commit together. Lease/cancellation
            // concurrency tokens prevent a stale attempt publishing its result.
            await db.SaveChangesAsync(execution.Token);
            if (transaction is not null) await transaction.CommitAsync(execution.Token);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Keep the lease: an accepted job is recovered after restart.
        }
        catch (OperationCanceledException)
        {
            var leaseFailure = Volatile.Read(ref leaseMonitor.Failure);
            if (leaseFailure is not null)
                await FinalizeFailure(id, token, "Failed", "No fue posible mantener el control del trabajo. El resultado no se publicó parcialmente.",
                    IsTransient(leaseFailure), CancellationToken.None);
            else
                await FinalizeFailure(id, token, "Cancelled", null, false, CancellationToken.None);
        }
        catch (Exception exception)
        {
            var transient = IsTransient(exception);
            var message = exception switch
            {
                ReportValidationException validation => validation.Message,
                RmfcValidationException validation => validation.Message,
                DbUpdateConcurrencyException => "El trabajo o el informe cambió durante el proceso. Consulta su estado antes de repetirlo.",
                _ => "No fue posible completar el proceso. El resultado no se publicó parcialmente."
            };
            logger.LogWarning("Report job {JobId} attempt failed: {ErrorType}", id, exception.GetType().Name);
            await FinalizeFailure(id, token, "Failed", message, transient, CancellationToken.None);
        }
        finally
        {
            heartbeatStop.Cancel();
            try
            {
                if (heartbeat is not null)
                {
                    try { await heartbeat; }
                    catch (OperationCanceledException) { }
                    catch (Exception exception)
                    { logger.LogWarning("Report job {JobId} lease cleanup failed: {ErrorType}", id, exception.GetType().Name); }
                }
            }
            finally { contexts.HttpContext = previousContext; }
        }
    }

    private async Task Authorize(CommercialReportJob job, IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<ApplicationDbContext>();
        var stamp = await db.Users.AsNoTracking().Where(u => u.Id == job.OwnerUserId).Select(u => u.SecurityStamp).SingleOrDefaultAsync(ct);
        var user = await services.GetRequiredService<ICurrentUserService>().GetCurrentAsync(ct);
        if (user is not { IsActive: true, MustChangePassword: false } || user.Id != job.OwnerUserId
            || ReportJobService.StampHash(stamp) != job.OwnerSecurityStampHash
            || !user.Permissions.Contains(ReportJobService.RequiredPermission(job.Kind)))
            throw new ReportValidationException("El acceso del usuario cambió. Inicia una nueva solicitud con tu sesión vigente.", 403);
    }

    private static bool IsTransient(Exception exception) => exception is Npgsql.NpgsqlException { IsTransient: true }
        || exception is TimeoutException
        || exception is DbUpdateException { InnerException: Npgsql.NpgsqlException { IsTransient: true } };

    private async Task Heartbeat(Guid id, Guid token, CancellationTokenSource execution, LeaseMonitor monitor, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), clock, ct);
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var now = clock.GetUtcNow();
                var changed = await db.Set<CommercialReportJob>().Where(j => j.Id == id && j.LeaseToken == token
                    && j.Status == "Running" && !j.CancellationRequested).ExecuteUpdateAsync(set => set
                        .SetProperty(j => j.LeaseUntil, now.AddSeconds(Math.Clamp(options.Value.LeaseSeconds, 30, 3600))), ct);
                if (changed == 0) { execution.Cancel(); return; }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception exception)
        {
            // Stop the attempt when its lease cannot be monitored. Publication
            // still checks the fencing token inside the business transaction.
            Volatile.Write(ref monitor.Failure, exception);
            execution.Cancel();
            logger.LogWarning("Report job {JobId} lease monitor failed: {ErrorType}", id, exception.GetType().Name);
        }
    }

    private async Task FinalizeFailure(Guid id, Guid token, string status, string? error, bool retry, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var job = await db.Set<CommercialReportJob>().SingleOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || job.LeaseToken != token || job.Status != "Running") return;
        if (job.CancellationRequested) status = "Cancelled";
        else if (retry && job.Attempts < options.Value.MaximumAttempts) status = "Pending";
        job.Status = status; job.Error = error is null ? null : error[..Math.Min(error.Length, 1000)];
        job.UpdatedAt = clock.GetUtcNow(); job.LeaseUntil = null;
        job.NextAttemptAt = clock.GetUtcNow().AddSeconds(Math.Min(60, job.Attempts * 10));
        if (status == "Cancelled") job.InputContent = [];
        scope.ServiceProvider.GetRequiredService<ReportJobService>().Audit(job, "commercial.report_job.stopped", new { job.Kind, job.Status });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { /* A new attempt or cancellation won. */ }
    }
}
