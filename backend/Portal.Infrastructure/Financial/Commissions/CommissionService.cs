using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Portal.Application.Financial.Commissions;
using Portal.Domain.Financial.Commissions;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Financial.Commissions;

public sealed class CommissionService(ApplicationDbContext db, TimeProvider time)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string ReviewStatus = "En revisión";

    public async Task<string[]> Periods(CancellationToken ct) => (await db.Set<CommissionPeriod>().AsNoTracking()
        .OrderByDescending(period => period.Month).Select(period => period.Month).ToArrayAsync(ct))
        .Select(period => period.ToString("yyyy-MM")).ToArray();

    public async Task<string[]> PendingReviews(CancellationToken ct) => (await db.Set<CommissionPeriod>().AsNoTracking()
        .Where(period => period.Status == ReviewStatus)
        .OrderByDescending(period => period.Month).Select(period => period.Month).ToArrayAsync(ct))
        .Select(period => period.ToString("yyyy-MM")).ToArray();

    public async Task<CommissionView> Get(DateOnly month, CancellationToken ct)
    {
        var period = await db.Set<CommissionPeriod>().AsNoTracking().FirstOrDefaultAsync(row => row.Month == month, ct);
        return period is null
            ? new(month, Guid.Empty, "Sin archivos", [], false, CommissionData.Empty.Settings, null, [])
            : View(period, Read(period.Data));
    }

    public async Task<CommissionUploadPreview> PreviewUpload((string Name, byte[] Bytes)[] books, CancellationToken ct)
    {
        var prepared = books.Select(book => new CommissionExcelReader.WorkbookInput(
            Guid.NewGuid(), book.Name, Convert.ToHexStringLower(SHA256.HashData(book.Bytes)), book.Bytes)).ToArray();
        if (prepared.Select(book => book.Hash).Distinct().Count() != prepared.Length)
            throw new CommissionException("El mismo Excel se adjuntó más de una vez.");
        var (month, inputs) = CommissionExcelReader.ReadUpload(prepared);
        var existing = await db.Set<CommissionPeriod>().AsNoTracking().Where(row => row.Month == month)
            .Select(row => new { row.Version, row.Status }).SingleOrDefaultAsync(ct);
        return new(month, existing?.Version ?? Guid.Empty, existing?.Status ?? "Sin archivos", existing is not null,
            UploadFingerprint(prepared), inputs.Sales.Min(row => row.Day), inputs.Sales.Max(row => row.Day),
            inputs.Sales.Length, inputs.Receipts.Count(row => row.Collected >= month && row.Collected < month.AddMonths(1)));
    }

    public async Task<CommissionView> Upload(DateOnly month, Guid version, (string Name, byte[] Bytes)[] books,
        Guid actor, CancellationToken ct, string? previewFingerprint = null)
    {
        if (books.Length is 0 or > 5)
            throw new CommissionException("Adjunta entre uno y cinco archivos Excel.");
        var period = await db.Set<CommissionPeriod>().FindAsync([month], ct);
        if (period is null)
        {
            if (version != Guid.Empty) throw Conflict();
            period = new CommissionPeriod { Month = month };
            db.Add(period);
        }
        Editable(period, version);

        var existing = await db.Set<CommissionSource>().AsNoTracking().Where(item => item.Month == month)
            .Select(item => new { item.Id, item.Hash }).ToArrayAsync(ct);
        var byHash = existing.ToDictionary(item => item.Hash, item => item.Id);
        var prepared = new List<CommissionExcelReader.WorkbookInput>();
        var sources = new List<CommissionSource>();
        foreach (var (name, bytes) in books)
        {
            ct.ThrowIfCancellationRequested();
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (prepared.Any(input => input.Hash == hash))
                throw new CommissionException("El mismo Excel se adjuntó más de una vez.");
            if (!byHash.TryGetValue(hash, out var id))
            {
                id = Guid.NewGuid();
                sources.Add(new()
                {
                    Id = id, Month = month, Name = name, Content = bytes, Hash = hash,
                    CreatedAt = time.GetUtcNow(), CreatedBy = actor,
                });
            }
            prepared.Add(new(id, name, hash, bytes));
        }
        if (previewFingerprint is not null && previewFingerprint != UploadFingerprint(prepared))
            throw new CommissionException("Los archivos cambiaron. Revísalos nuevamente antes de guardar.", 409);
        var (detected, inputs) = CommissionExcelReader.ReadUpload(prepared);
        if (detected != month)
            throw new CommissionException("Los Excel no pertenecen al período confirmado.", 409);
        var prior = Read(period.Data);
        if (prior.Inputs.Files.Select(file => file.Hash).Order().SequenceEqual(inputs.Files.Select(file => file.Hash).Order()))
            return View(period, prior);
        if (prior.Inputs.Files.Length > 0)
            inputs = CommissionPartialUpload.Update(prior.Inputs, inputs);
        if (JsonSerializer.Serialize(inputs, Json) == JsonSerializer.Serialize(prior.Inputs, Json))
            return View(period, prior);
        db.AddRange(sources);
        return await Save(period, prior with { Inputs = inputs, Calculation = null }, actor, "Carga de Excel",
            string.Join(", ", inputs.Files.Select(file => file.Name)), ct);
    }

    public async Task<string[]> AdvisorSuggestions(DateOnly month, CancellationToken ct)
    {
        var value = await db.Set<CommissionPeriod>().AsNoTracking().Where(row => row.Month == month)
            .Select(row => row.Data).SingleOrDefaultAsync(ct);
        return value is null ? [] : CommissionCalculator.AdvisorSuggestions(month, Read(value).Inputs);
    }

    private static string UploadFingerprint(IEnumerable<CommissionExcelReader.WorkbookInput> books) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(books.Select(book => new { book.Name, book.Hash }))));

    public async Task<CommissionView> SetRules(DateOnly month, CommissionRulesChange request, Guid actor, CancellationToken ct)
    {
        CommissionCalculator.Validate(request.Settings);
        var (period, data) = await Load(month, request.Version, ct);
        Editable(period, request.Version);
        return await Save(period, data with { Settings = request.Settings, Calculation = null },
            actor, "Actualización de metas y tablas", null, ct, data.Settings, request.Settings);
    }

    public async Task<CommissionView> Recalculate(DateOnly month, CommissionChange request, Guid actor, CancellationToken ct)
    {
        var (period, data) = await Load(month, request.Version, ct);
        Editable(period, request.Version);
        var calculation = await Calculate(month, data, ct);
        return await Save(period, data with { Calculation = calculation }, actor, "Cálculo preliminar", null, ct);
    }

    public async Task<CommissionView> Review(DateOnly month, CommissionDecisionChange request, Guid actor, CancellationToken ct)
    {
        var (period, data) = await Load(month, request.Version, ct);
        Editable(period, request.Version);
        var decision = request.Decision;
        if (decision is null || string.IsNullOrWhiteSpace(decision.Reason) || decision.Reason.Length > 1000 ||
            (decision.Advisor?.Length ?? 0) > 160 || (decision.Line?.Length ?? 0) > 120 ||
            decision.Receivable is <= 0 or > 1_000_000_000_000_000m ||
            decision.AdjustedCollection is < 0 or > 1_000_000_000_000_000m ||
            decision.SettledOn is { } date && (date < month || date >= month.AddMonths(1)))
            throw new CommissionException("Registra un motivo y verifica los datos de la resolución.");
        var issue = data.Calculation?.Reviews.FirstOrDefault(review => review.Key == decision.Key);
        if (issue is null) throw new CommissionException("La novedad ya no corresponde al cálculo. Recalcula y vuelve a abrirla.", 409);
        var actions = issue.Kind switch
        {
            "Origen" => new[] { "excluir" },
            "Venta" => ["asignar", "excluir", "aceptar"],
            "Recaudo" => ["confirmar", "excluir", "pendiente", "aceptar"],
            "Conciliación" => ["aceptar"],
            _ => [],
        };
        if (!actions.Contains(decision.Action) ||
            decision.Action == "asignar" && string.IsNullOrWhiteSpace(decision.Advisor) ||
            decision.Action != "confirmar" && (decision.Receivable is not null || decision.AdjustedCollection is not null || decision.SettledOn is not null || decision.Credit is not null) ||
            decision.SettledOn is not null && decision.AdjustedCollection is null ||
            decision.AdjustedCollection is not null && (decision.SettledOn is null || decision.Receivable is null))
            throw new CommissionException("Selecciona una resolución válida para esta novedad.");

        var updated = data with { Decisions = [.. data.Decisions.Where(item => item.Key != decision.Key), decision] };
        return await Save(period, updated with { Calculation = await Calculate(month, updated, ct) },
            actor, "Resolución de novedad", decision.Key + " · " + decision.Reason.Trim(), ct);
    }

    public async Task<CommissionView> Send(DateOnly month, CommissionChange request, Guid actor, CancellationToken ct)
    {
        var (period, data) = await Load(month, request.Version, ct);
        Editable(period, request.Version);
        if (data.Calculation is null)
            throw new CommissionException("Calcula la liquidación antes de enviarla a revisión.");
        var calculation = await Calculate(month, data, ct);
        if (!calculation.Ready)
            throw new CommissionException("Resuelve las novedades pendientes antes de enviar a revisión.");
        period.Status = ReviewStatus;
        return await Save(period, data with { Calculation = calculation }, actor, "Envío a revisión", null, ct);
    }

    public async Task<CommissionView> Decide(DateOnly month, CommissionChange request, bool approve, Guid actor, CancellationToken ct)
    {
        var (period, data) = await Load(month, request.Version, ct);
        if (period.Status != ReviewStatus || data.Calculation is null || !data.Calculation.Ready)
            throw new CommissionException("La liquidación debe estar en revisión y sin novedades pendientes.", 409);
        if (!approve)
        {
            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 1000)
                throw new CommissionException("Escribe la observación al devolver la liquidación.");
            period.Status = "Devuelta";
            return await Save(period, data, actor, "Devolución", request.Reason.Trim(), ct);
        }
        var check = await Calculate(month, data, ct);
        if (!check.Ready || JsonSerializer.Serialize(check, Json) != JsonSerializer.Serialize(data.Calculation, Json))
            throw new CommissionException("Cambiaron las fuentes o el estado de las facturas. Devuelve el período y vuelve a calcular.", 409);
        db.AddRange(check.Claims.Select(key => new CommissionSettlement { InvoiceKey = key, Month = month }));
        period.Status = "Aprobada";
        return await Save(period, data, actor, "Aprobación", null, ct);
    }

    public async Task<(byte[] Bytes, bool Approved)> Export(DateOnly month, bool preliminary, string? advisor, CancellationToken ct)
    {
        var report = await Get(month, ct);
        if (report.Calculation is null || (report.Status != "Aprobada" && !preliminary))
            throw new CommissionException("El archivo final requiere una liquidación aprobada.", 409);
        return (CommissionExcelExport.Create(FilterExport(report, advisor)), report.Status == "Aprobada");
    }

    private static CommissionView FilterExport(CommissionView view, string? advisor)
    {
        if (string.IsNullOrWhiteSpace(advisor)) return view;
        var key = CommissionText.Key(advisor);
        var report = view.Calculation!;
        var totals = report.Totals.Where(row => CommissionText.Key(row.Advisor) == key).ToArray();
        if (totals.Length != 1) throw new CommissionException("El asesor no existe en el período.", 404);
        var rules = view.Settings.Advisors.Where(row => CommissionText.Key(row.Name) == key).ToArray();
        var chief = rules.Any(row => row.Chief);
        var lines = report.Lines.Where(row => CommissionText.Key(row.Advisor) == key)
            .Select(row => chief ? row : row with { ChiefCommission = 0 }).ToArray();
        var sales = report.Sales.Where(row => CommissionText.Key(row.Advisor) == key).ToArray();
        var origins = sales.Select(row => row.Sale.Origin).Concat(lines.SelectMany(row => row.Receipts.Select(receipt => receipt.Origin)))
            .ToHashSet();
        // Multi-advisor reconciliation and source-only errors belong in the general report.
        var reviews = report.Reviews.Where(row => row.Origins.Length > 0 && row.Origins.All(origins.Contains)).ToArray();
        var used = origins.Select(row => row.FileId).ToHashSet();
        return view with { Calculation = new(totals, sales, lines, reviews, [], report.Sources.Where(row => used.Contains(row.Id)).ToArray()),
            Files = [], Settings = new(rules), History = [] };
    }

    private async Task<CommissionCalculation> Calculate(DateOnly month, CommissionData data, CancellationToken ct)
    {
        if (!data.Inputs.Complete)
            throw new CommissionException("Adjunta los Excel de Cuenta 4, COM003 y Ventas y Costos para calcular la liquidación.");
        var pendingInvoices = data.Inputs.Receipts.Select(row => row.InvoiceKey).ToHashSet();
        var previous = await db.Set<CommissionPeriod>().AsNoTracking()
            .Where(row => row.Month < month && row.Status == "Aprobada")
            .OrderBy(row => row.Month).Select(row => row.Data).ToArrayAsync(ct);
        var history = previous.Select(Read).Select(item => new
        {
            Receipts = item.Inputs.Receipts.Where(row => pendingInvoices.Contains(row.InvoiceKey)).ToArray(),
            item.Inputs.Files,
        }).Where(item => item.Receipts.Length > 0).ToArray();
        var sources = history.SelectMany(item => item.Files).Concat(data.Inputs.Files).DistinctBy(file => file.Id).ToArray();
        var settled = await db.Set<CommissionSettlement>().AsNoTracking().ToDictionaryAsync(row => row.InvoiceKey, row => row.Month, ct);
        return CommissionCalculator.Calculate(month, data, history.SelectMany(item => item.Receipts), settled, sources);
    }

    private async Task<(CommissionPeriod Period, CommissionData Data)> Load(DateOnly month, Guid version, CancellationToken ct)
    {
        var existing = await db.Set<CommissionPeriod>().FindAsync([month], ct)
            ?? throw new CommissionException("Primero adjunta el Excel del período.", 404);
        if (version != existing.Version) throw Conflict();
        return (existing, Read(existing.Data));
    }

    private async Task<CommissionView> Save(CommissionPeriod period, CommissionData data, Guid actor,
        string action, string? note, CancellationToken ct,
        CommissionSettings? rulesBefore = null, CommissionSettings? rulesAfter = null)
    {
        data = data with { History = [.. data.History, new(time.GetUtcNow(), actor, action, note, rulesBefore, rulesAfter)] };
        period.Version = Guid.NewGuid();
        period.Data = JsonSerializer.Serialize(data, Json);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw Conflict(); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { throw Conflict(); }
        return View(period, data);
    }

    private static void Editable(CommissionPeriod period, Guid version)
    {
        if (period.Version != version) throw Conflict();
        if (period.Status is not ("Borrador" or "Devuelta"))
            throw new CommissionException("Solo un borrador o un período devuelto se puede editar.", 409);
    }

    private static CommissionException Conflict() => new("La liquidación cambió. Recarga el período y vuelve a intentar.", 409);
    private static CommissionData Read(string value) => value == "{}" ? CommissionData.Empty
        : JsonSerializer.Deserialize<CommissionData>(value, Json) ?? throw new InvalidDataException("Invalid commission period.");
    private static CommissionView View(CommissionPeriod row, CommissionData data) =>
        new(row.Month, row.Version, row.Status, data.Inputs.Files, data.Inputs.Complete, data.Settings, data.Calculation, data.History);
}
