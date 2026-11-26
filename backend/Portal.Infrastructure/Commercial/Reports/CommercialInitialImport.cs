using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.Rmfc;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Application.Commercial.Trafico;
using Portal.Domain.Auditing;
using Portal.Domain.Commercial.Reports;
using Portal.Domain.Commercial.Rmfc;
using Portal.Domain.Commercial.SalesControl;
using Portal.Domain.Commercial.SalesDashboard;
using Portal.Domain.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Reports;

// Explicit offline DEV operation. It is never called by an HTTP request or by
// normal startup. All inserts and the receipt commit in one transaction.
public static partial class CommercialInitialImport
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { NumberHandling = JsonNumberHandling.AllowReadingFromString };
    private static string Save<T>(T value) => JsonSerializer.Serialize(value, Json);
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static async Task<object> Run(ApplicationDbContext db, string directory, Guid owner, CancellationToken ct)
    {
        var root = Path.GetFullPath(directory);
        var manifestBytes = await File.ReadAllBytesAsync(Path.Combine(root, "manifest.json"), ct);
        var manifestHash = Hash(manifestBytes);
        var input = JsonSerializer.Deserialize<ImportManifest>(manifestBytes, Json)
            ?? throw new InvalidOperationException("Missing import manifest.");
        if (input.FormatVersion != 1 || input.Files.Length != 26 || input.Monthly.Length != 23 || input.History.Length != 5175)
            throw new InvalidOperationException("The authorized initial import scope does not match.");
        if (!await db.Users.AnyAsync(u => u.Id == owner && u.IsActive, ct)) throw new InvalidOperationException("The previous commercial owner is unavailable.");
        if ((await db.Database.GetPendingMigrationsAsync(ct)).Any()) throw new InvalidOperationException("The schema is not current.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(746204004)", ct);
        var action = "commercial.initial_real_import";
        var prior = await db.AuditEvents.AsNoTracking().Where(a => a.Action == action).Select(a => a.Metadata).SingleOrDefaultAsync(ct);
        if (prior is not null)
        {
            if (!prior.Contains(manifestHash, StringComparison.Ordinal)) throw new InvalidOperationException("Another initial import is already recorded.");
            return new { alreadyImported = true, manifestHash };
        }
        if (await db.CommercialReports.AnyAsync(ct) || await db.CommercialReportSources.AnyAsync(ct) || await db.OpReportRecords.AnyAsync(ct)
            || await db.RmfcReports.AnyAsync(ct) || await db.Set<TraficoEntry>().AnyAsync(ct) || await db.Set<SalesControlBoard>().AnyAsync(ct)
            || await db.Set<SalesDashboardPeriod>().AnyAsync(ct) || await db.ProductionOrders.AnyAsync(ct))
            throw new InvalidOperationException("Initial import requires the verified empty Commercial module. No existing rows were replaced.");
        var now = DateTimeOffset.UtcNow;
        var sources = new Dictionary<string, CommercialReportSource>(StringComparer.Ordinal);
        foreach (var file in input.Files)
        {
            if (Path.GetFileName(file.Path) != file.Path || file.Path != file.Sha256 + ".xlsx") throw new InvalidOperationException("Invalid source path.");
            var bytes = await File.ReadAllBytesAsync(Path.Combine(root, file.Path), ct);
            if (Hash(bytes) != file.Sha256) throw new InvalidOperationException("The original source checksum changed.");
            var source = new CommercialReportSource { Id = Guid.NewGuid(), OwnerUserId = owner, Kind = file.Kind,
                FileName = file.FileName, Sha256 = file.Sha256, OriginalBytes = bytes, CreatedAt = now };
            sources.Add(file.Sha256, source); db.Add(source);
        }
        var opSource = sources.Values.Single(s => s.Kind == "ops");
        var history = new List<OpRecordDto>();
        foreach (var row in input.History)
        {
            if (row.Cells.Length != 21 || string.IsNullOrWhiteSpace(row.Cells[0])) throw new InvalidOperationException("Invalid historical source row.");
            var id = Guid.NewGuid(); var data = new OpRecordData { Cells = row.Cells, RegistryId = id, Origin = "Registro histórico" };
            var record = new ProductionOrderReportRecord { Id = id, SourceId = opSource.Id, SourceRow = row.Row,
                Number = row.Cells[0].Trim(), Client = row.Cells[5][..Math.Min(row.Cells[5].Length, 500)],
                Product = row.Cells[9][..Math.Min(row.Cells[9].Length, 500)], DataJson = JsonSerializer.Serialize(data), CapturedByUserId = owner, CapturedAt = now };
            db.Add(record); history.Add(new(id, record.Number, "", record.Client, record.Product, null, now, "Registro histórico", data));
        }
        var snapshot = await HistorySnapshotStore.Intern(db, HistorySnapshotStore.SalesKind, history, h => h.Id,
            h => string.Join(" ", h.Data.Cells), now, ct);
        var reports = new Dictionary<string, CommercialReport>(StringComparer.Ordinal);
        var allMonthly = new List<ControlMonthly>(); var pending = new List<object>();
        foreach (var period in input.Monthly.OrderBy(m => m.Month, StringComparer.Ordinal))
        {
            var source = sources[period.Sha256];
            var data = ReportExcel.ReadSales(source.OriginalBytes, source.Id, source.FileName, source.Sha256, true);
            if (!data.ImportedFinalWorkbook || data.Preparation is not { } prepared) throw new InvalidOperationException("A monthly workbook is not a finalized source format.");
            data.SourceMonth = period.Month;
            prepared.HistoryFingerprint = ReportPreparationEngine.HistoryFingerprint(history);
            prepared.IdentityKey = SalesReportEngine.Key("import-final-v1", source.Sha256, prepared.HistoryFingerprint);
            if (period.ConfigurationIssue is not null) data.Warnings.Add("Revisar clasificación de cumplimiento del Excel: " + period.ConfigurationIssue);
            ReportReviewPolicy.Reconcile(data);
            var summary = ReportReviewPolicy.Summary(data);
            if (prepared.Rows.Count > 0 && summary.PendingCases == 0)
                ReportReviewPolicy.Approve(prepared, "initial-import:owner-authorized", 1, now);
            else pending.Add(new { period.Month, rows = prepared.Rows.Count, cases = summary.PendingCases });
            var report = new CommercialReport { Id = Guid.NewGuid(), OwnerUserId = owner, Name = "Ventas — " + period.Month,
                CreatedAt = now, UpdatedAt = now, DataJson = Save(data), TotalRows = prepared.Rows.Count, TotalPending = summary.PendingCases,
                MetadataVersion = 1, HistorySnapshotId = snapshot.Id, PreparationIdentity = prepared.IdentityKey };
            source.ReportId = report.Id; db.Add(report); reports.Add(period.Month, report);
            allMonthly.AddRange(prepared.Rows.Select(r => new ControlMonthly(report.Id, report.Name, r.Key,
                r.Op.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), r.Factura, r.Number,
                DateOnly.TryParseExact(r.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
                r.Client, r.Amount, r.IsRemission)));
            var config = SalesDashboardEngine.Normalize(period.Month, new(1,
                ReportReviewPolicy.IsApproved(prepared, 1) ? [report.Id] : [], period.Target, period.SellerTargets, period.ExcludedLines))
                with { SourceConfigurationIssue = period.ConfigurationIssue, SellerComplianceUsesTotalSales = true };
            db.Add(new SalesDashboardPeriod { Id = Guid.NewGuid(), OwnerUserId = owner, Month = period.Month, SettingsJson = Save(config), UpdatedAt = now });
        }
        var controlSource = sources.Values.Single(s => s.Kind == "legacy-control");
        var canonical = LegacyControlWorkbook.Read(controlSource.OriginalBytes, input.Cutoff.Year);
        var canonicalRemissions = canonical.Remissions.ToDictionary(r => r.Row);
        var canonicalControl = canonical.General.ToDictionary(r => r.Row);
        input = input with { Control = input.Control.Select(row =>
        {
            var parsed = canonicalControl[row.Row];
            return row with { Quantity = parsed.Quantity, UnitPrice = parsed.UnitPrice, OrderValue = parsed.OrderValue,
                Invoiced = LegacyControlWorkbook.EffectiveInvoiced(canonical, parsed), Pending = parsed.Pending, PendingQuantity = parsed.PendingQuantity };
        }).ToArray() };
        input = input with { Remissions = input.Remissions.Select(row =>
        {
            var parsed = canonicalRemissions[row.Row]; var cell = parsed.Source;
            return row with { Date = cell.McnFecha, Type = cell.McnTipoDoc!, Number = cell.McnNumeDoc!,
                Quantity = cell.McnCantid, Amount = cell.McnParciO, Balance = parsed.Balance };
        }).ToArray() };
        var rmfcHistory = history.Select(h => new RmfcHistoryEntry { Id = h.Id, Op = h.Number, Client = h.Data.Cells[5], Nit = h.Data.Cells[4],
            Reference = h.Data.Cells[6], ProductCode = h.Data.Cells[8], Product = h.Data.Cells[9] }).ToList();
        var rmfcData = new RmfcReportData { History = rmfcHistory };
        var declared = new Dictionary<Guid, ImportRemission>();
        foreach (var row in input.Remissions)
        {
            var id = Guid.NewGuid(); declared.Add(id, row);
            rmfcData.SourceRows.Add(new RmfcSourceRow { Id = id, ExcelRow = row.Row, Sheet = "REMISIONES", ImportedFinalRow = true, SourceProfile = LegacyControlWorkbook.Profile,
                VinNombre = row.Client, ProNombre = row.Product, McnFecha = row.Date, McnTipoDoc = row.Type,
                McnNumeDoc = row.Number, McnCantid = row.Quantity, McnParciO = row.Amount, SourceCells = row.Original });
        }
        rmfcData.OriginalRows = [.. rmfcData.SourceRows];
        var baseline = RmfcEngine.Prepare(rmfcData.SourceRows, rmfcHistory);
        foreach (var row in baseline.Rows)
        {
            var original = declared[row.SourceRowIds.Single()];
            var matches = rmfcHistory.Where(h => h.Op.Trim() == original.Op.Trim()).ToArray();
            rmfcData.Decisions.Rows.Add(new(row.Id, row.SourceRowIds, ["op", "balance"], row with
                { Op = original.Op, SelectedHistoryId = matches.Length == 1 ? matches[0].Id : null, Balance = original.Balance }));
        }
        rmfcData.Preparation = RmfcEngine.Prepare(rmfcData.SourceRows, rmfcHistory, rmfcData.Decisions);
        var rmfcSnapshot = await HistorySnapshotStore.Intern(db, HistorySnapshotStore.RmfcKind, rmfcHistory, h => h.Id,
            h => string.Join(" ", h.Op, h.Client, h.Reference, h.Product), now, ct);
        rmfcData.History = [];
        var rmfc = new CommercialRmfcReport { Id = Guid.NewGuid(), OwnerUserId = owner, Name = "Remisiones — corte " + input.Cutoff,
            RuleVersion = RmfcEngine.CurrentRuleVersion, DataJson = Save(rmfcData), OriginalFileName = controlSource.FileName,
            OriginalSha256 = controlSource.Sha256, OriginalBytes = controlSource.OriginalBytes, HistorySnapshotId = rmfcSnapshot.Id,
            HistoryFingerprint = rmfcSnapshot.Fingerprint, MetadataVersion = 3, TotalRows = rmfcData.Preparation.Rows.Length,
            TotalPending = rmfcData.Preparation.TotalOpPending, CreatedAt = now, UpdatedAt = now };
        db.Add(rmfc);
        var refs = new ControlSource[] { new(controlSource.Id, "control-import", controlSource.FileName, 1) };
        var selection = new ControlSelection([], []);
        var documents = input.Remissions.Select(r => new ControlDocument(rmfc.Id, rmfc.Name, r.Row.ToString(CultureInfo.InvariantCulture),
            r.Op, r.Type, r.Number, r.Date, r.Client, r.Product, r.Quantity, r.Amount, r.Balance)).ToArray();
        var controlSnapshot = new ControlSnapshot(selection, refs, [], documents, allMonthly.ToArray())
            { SourceCutoff = new DateTimeOffset(input.Cutoff.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-5)) };
        var board = new SalesControlBoard { Id = Guid.NewGuid(), OwnerUserId = owner, SnapshotJson = Save(controlSnapshot),
            SelectionJson = Save(selection), SourcesJson = Save(refs), UpdatedAt = now };
        db.Add(board);
        var duplicateOps = 0;
        foreach (var group in input.Control.GroupBy(r => r.Op.Trim(), StringComparer.Ordinal))
        {
            var rows = group.ToArray(); var row = rows[0]; var notes = new List<string>();
            var ambiguous = rows.Length > 1;
            if (ambiguous) { duplicateOps++; notes.Add($"La OP aparece en {rows.Length} filas del Excel. Se conservan todas las partidas del original y se agregan sus importes; la OP se cuenta una vez."); }
            if (row.Ingress is null) notes.Add("Fecha de ingreso no informada en el original.");
            if (row.Pending is null) notes.Add("Saldo pendiente vacío o no numérico en el original.");
            notes.Add("Origen: OPS GENERAL, filas " + string.Join(", ", rows.Select(r => r.Row)) + ".");
            decimal? Total(Func<ImportControl, decimal?> select) => rows.All(r => select(r).HasValue) ? rows.Sum(r => select(r)!.Value) : null;
            var values = new TraficoValues(row.Client, row.Reference, "", row.Executive, row.Delivery,
                Total(r => r.Quantity), rows.Select(r => r.UnitPrice).Distinct().Count() == 1 ? row.UnitPrice : null, Total(r => r.OrderValue), row.Ingress);
            var planned = rows.Where(r => r.Forecast.HasValue).Sum(r => r.Forecast!.Value);
            var forecasts = rows.Any(r => r.Forecast.HasValue)
                ? new ControlForecast[] { new(input.ForecastMonth, planned) } : [];
            var calc = new ControlCalculated(rows.Select(r => r.Ingress).Distinct().Count() == 1 ? row.Ingress : null,
                values, rows.Select(r => r.Invoice).Where(v => v.Length > 0 && !v.StartsWith('#')).Distinct().ToArray(),
                allMonthly.Where(m => m.Ops.Contains(group.Key) && m.Date.HasValue).Select(m => m.Date!.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture)).Distinct().Order().ToArray(),
                Total(r => r.Invoiced), Total(r => r.Pending), Total(r => r.PendingQuantity), notes.ToArray(), false)
                { ForecastCoverage = [input.ForecastMonth], SourcePlans = rows.Any(r => r.Status is "Planta" or "Inventario" or "Pendiente de Facturar")
                    ? LegacyControlWorkbook.Plans(canonical, group.Key, controlSource.Sha256) : [] };
            db.Add(new SalesControlEntry { Id = Guid.NewGuid(), BoardId = board.Id, Op = group.Key,
                Status = rows.Select(r => r.Status).Distinct().Count() == 1 ? row.Status : "Sin determinar", Observation = row.Observation,
                Client = row.Client, Reference = row.Reference, Executive = row.Executive, Months = string.Join(" ", calc.Months),
                CalculatedJson = Save(calc), Pending = calc.Pending, ForecastJson = Save(forecasts), UpdatedAt = now });
        }
        var trafficSource = sources.Values.Single(s => s.Kind == "legacy-traffic");
        var tracked = 0; var rejected = 0; var unconfirmed = 0;
        foreach (var group in input.Traffic.GroupBy(r => r.Op.Trim(), StringComparer.Ordinal))
        {
            var rows = group.ToArray(); var ingress = rows.Select(r => r.ManagerIngress).Where(d => d.HasValue).Distinct().ToArray();
            if (ingress.Length != 1 || ingress[0]!.Value > DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(-5)).DateTime)) { rejected += rows.Length; continue; }
            var statuses = rows.Select(r => r.Status ?? "POR CONFIRMAR").Distinct().ToArray();
            var status = statuses.Length == 1 ? statuses[0] : "POR CONFIRMAR";
            if (!TraficoEngine.Statuses.Contains(status)) throw new InvalidOperationException("Unsupported imported traffic state.");
            if (status == "POR CONFIRMAR") unconfirmed++;
            var parts = rows.Select(r => new TraficoSourceRow { Op = r.Op, Sheet = r.Sheet, Row = r.Row, File = trafficSource.FileName,
                Client = r.Client, Reference = r.Reference, Executive = r.Executive, ManagerIngress = r.ManagerIngress, Delivery = r.Delivery,
                Quantity = r.Quantity, UnitPrice = r.UnitPrice, Remission = r.Remission, RemissionDate = r.RemissionDate,
                RemissionValue = r.RemissionValue, Invoice = r.Invoice, InvoiceDate = r.InvoiceDate, InvoiceValue = r.InvoiceValue, Original = r.Original }).ToArray();
            var sourcesByKind = new Dictionary<string, TraficoSourceRow[]> { ["retained"] = parts };
            var resolved = TraficoEngine.Resolve(sourcesByKind);
            var deliveries = rows.Select(r => r.Delivery).Where(d => d.HasValue).Distinct().ToArray();
            var controlDeliveries = canonical.General.Where(r => r.Op == group.Key).Select(r => r.Delivery).Where(d => d.HasValue).Distinct().ToArray();
            var edits = new TraficoValueEdits([], TraficoManualValues.EmptyValues) { SourceDelivery = deliveries.Length == 1 ? deliveries[0]
                : deliveries.Length == 0 && controlDeliveries.Length == 1 ? controlDeliveries[0] : null,
                SourceDeliveryOrigin = deliveries.Length == 0 && controlDeliveries.Length == 1
                    ? new(controlSource.FileName, controlSource.Sha256, "OPS GENERAL", canonical.General.Where(r => r.Op == group.Key && r.Delivery == controlDeliveries[0]).Select(r => r.Row).ToArray()) : null };
            db.Add(new TraficoEntry { Id = Guid.NewGuid(), Op = group.Key, IsTracked = true, IngressDate = ingress[0]!.Value, Status = status,
                Observation = "Importado del informe original. " + (status == "POR CONFIRMAR" ? "Estado pendiente de confirmar: " + rows[0].SourceStatus : ""),
                Client = resolved.Client, Reference = resolved.Reference, Executive = resolved.Executive, SourcesJson = Save(sourcesByKind), ManualValuesJson = Save(edits), UpdatedAt = now });
            tracked++;
        }
        db.Add(new TraficoBatch { Id = Guid.NewGuid(), OwnerUserId = owner, Kind = "legacy-traffic", Sha256 = trafficSource.Sha256,
            FileName = trafficSource.FileName, OriginalBytes = trafficSource.OriginalBytes, RowsJson = Save(input.Traffic), State = "Imported",
            CreatedAt = now, AppliedAt = now, IgnoredRows = rejected });
        var receipt = new { input.Operation, manifestHash, files = sources.Count, historyRows = history.Count, monthlyReports = reports.Count,
            pendingReports = pending, controlOrders = input.Control.Select(r => r.Op.Trim()).Distinct().Count(), duplicateOps,
            remissions = rmfc.TotalRows, remissionsPendingOp = rmfc.TotalPending, trafficOrders = tracked, trafficRejectedRows = rejected,
            trafficUnconfirmed = unconfirmed, input.Cutoff, input.TrafficCutoff, input.ForecastMonth, actor = "owner-authorized-initial-import", completedAt = now };
        db.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), ActorUserId = null, Action = action, EntityType = "CommercialInitialImport",
            EntityId = manifestHash, Metadata = Save(receipt), Result = "success", OccurredAt = now });
        await db.SaveChangesAsync(ct);
        // Source reconciliation and real service reads must pass before any
        // imported row becomes visible outside this transaction.
        await Verify(db, directory, owner, ct);
        await transaction.CommitAsync(ct);
        return receipt;
    }

    private sealed record ImportFile(string Path, string FileName, string Sha256, string Kind, string? Month);
    private sealed record ImportPeriod(string Sha256, string Month, decimal? Target, DashboardSellerTarget[] SellerTargets, string[] ExcludedLines,
        string? ConfigurationIssue, decimal? SourceComplianceBase, decimal ExpectedBookSales, decimal ExpectedBookBasis, FinalSourceRow[] SourceRows);
    private sealed record FinalSourceRow(int Row, string Op, string Type, string Number, DateOnly? Date, string Client, string Term,
        decimal? Amount, string Detail, string Line, string Seller);
    private sealed record ImportHistory(int Row, string[] Cells);
    private sealed record ImportRemission(int Row, DateOnly? Date, string Client, string Product, string Op, string Type, string Number, decimal? Quantity, decimal? Amount, string Balance, Dictionary<string,string> Original);
    private sealed record ImportControl(int Row, string Op, string Status, DateOnly? Ingress, DateOnly? Delivery, string Client, string Reference, string Executive,
        decimal? Quantity, decimal? UnitPrice, decimal? OrderValue, string Invoice, DateOnly? InvoiceDate, string Observation, decimal? Invoiced,
        decimal? PendingQuantity, decimal? Pending, decimal? Forecast, Dictionary<string,string> Original);
    private sealed record ImportTraffic(int Row, string Sheet, string Op, DateOnly? ManagerIngress, DateOnly? Delivery, string Client, string Reference,
        string Executive, decimal? Quantity, decimal? UnitPrice, string Remission, DateOnly? RemissionDate, decimal? RemissionValue,
        string Invoice, DateOnly? InvoiceDate, decimal? InvoiceValue, string? Status, string SourceStatus, Dictionary<string,string> Original);
    private sealed record ImportManifest(int FormatVersion, string Operation, ImportFile[] Files, ImportPeriod[] Monthly, ImportHistory[] History,
        ImportControl[] Control, ImportRemission[] Remissions, ImportTraffic[] Traffic, DateOnly Cutoff, DateOnly TrafficCutoff, string ForecastMonth);
}
