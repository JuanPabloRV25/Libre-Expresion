using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.Trafico;
using Portal.Application.Identity;
using Portal.Domain.Commercial.SalesControl;
using Portal.Infrastructure.Commercial.Rmfc;
using Portal.Infrastructure.Commercial.SalesControl;
using Portal.Infrastructure.Commercial.SalesDashboard;
using Portal.Infrastructure.Commercial.Trafico;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Reports;

public static partial class CommercialInitialImport
{
    public static async Task<object> Verify(ApplicationDbContext db, string directory, Guid owner, CancellationToken ct)
    {
        var input = JsonSerializer.Deserialize<ImportManifest>(await File.ReadAllBytesAsync(Path.Combine(directory, "manifest.json"), ct), Json)!;
        await using var tx = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct) : null;
        if (tx is not null) await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
        var sourceHashes = await db.CommercialReportSources.AsNoTracking().Select(s => new { s.Id, s.Sha256, s.OriginalBytes }).ToArrayAsync(ct);
        if (sourceHashes.Length != input.Files.Length || sourceHashes.Any(s => Hash(s.OriginalBytes) != s.Sha256)
            || !sourceHashes.Select(s => s.Sha256).Order().SequenceEqual(input.Files.Select(f => f.Sha256).Order()))
            throw new InvalidOperationException("Original source preservation failed.");
        var saved = await db.CommercialReports.AsNoTracking().ToArrayAsync(ct);
        var verifiedRows = 0;
        foreach (var period in input.Monthly)
        {
            var report = saved.Single(r => r.Name == "Ventas — " + period.Month);
            var data = JsonSerializer.Deserialize<SalesReportData>(report.DataJson, Json)!;
            var groups = data.Preparation!.Rows;
            if (groups.Count != period.SourceRows.Length || data.Details.Count != groups.Count)
                throw new InvalidOperationException($"Final source row count mismatch: {period.Month}; expected {period.SourceRows.Length}, actual {groups.Count}.");
            foreach (var original in period.SourceRows)
            {
                var detail = data.Details.Single(d => d.SourceRow == original.Row);
                var row = groups.Single(g => g.DetailIds.Contains(detail.Id));
                if (row.Op != original.Op || row.Factura != original.Type || row.Number != original.Number
                    || row.Date != (original.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "")
                    || row.Client != original.Client || row.Term != original.Term || row.Line != original.Line || row.Seller != original.Seller
                    || row.Amount != original.Amount || detail.Detail != original.Detail || detail.SourceAmountMissing != !original.Amount.HasValue)
                    throw new InvalidOperationException("Final source row content mismatch: " + period.Month + ", row " + original.Row);
                verifiedRows++;
            }
        }
        var account = await db.Users.AsNoTracking().SingleAsync(u => u.Id == owner, ct);
        var permissions = await (from ur in db.UserRoles join rp in db.RolePermissions on ur.RoleId equals rp.RoleId
            join p in db.Permissions on rp.PermissionId equals p.Id where ur.UserId == owner && p.IsActive select p.Code).Distinct().ToArrayAsync(ct);
        var current = new OperationUser(new(account.Id, account.UserName ?? "", account.FirstName, account.LastName, account.Email ?? "",
            null, [], [], [], permissions, account.IsActive, account.MustChangePassword));
        var clock = TimeProvider.System;
        var monthly = new CommercialReportService(db, current, clock);
        using var catalogs = new TraficoSellerCatalog();
        var trafficSnapshot = new TraficoImportedSnapshot(db);
        var executives = new TraficoExecutives(db, catalogs, trafficSnapshot);
        var traffic = new TraficoService(db, current, clock, executives, trafficSnapshot);
        var rmfc = new RmfcReportService(db, current, clock);
        var control = new SalesControlService(db, current, clock, new(traffic, rmfc, monthly), executives);
        var dashboard = new SalesDashboardService(db, current, clock, monthly, control, traffic);
        var results = new List<object>();
        foreach (var period in input.Monthly.OrderBy(p => p.Month, StringComparer.Ordinal))
        {
            var read = await dashboard.Get(period.Month, ct, true);
            if (period.Month is "2025-04" or "2026-02" or "2026-05")
            {
                if (!read.View.Metrics.ComplianceBase.Complete || read.View.Metrics.Compliance is null || read.View.Metrics.Difference is null)
                    throw new InvalidOperationException("Explicit cancelled documents still block monthly target metrics.");
                if (period.Month == "2026-05" && (read.View.Metrics.ComplianceBase.Value != 536312119m
                    || read.View.Metrics.Compliance != 1.072624238m || read.View.Metrics.Difference != 36312119m))
                    throw new InvalidOperationException("May target metrics do not reconcile with the workbook.");
            }
            if (!read.Settings.SellerComplianceUsesTotalSales)
                throw new InvalidOperationException("The initial advisor ratio must preserve the workbook's total-sales / advisor-target rule.");
            if (period.Month == "2026-10" && (read.View.Metrics.SalesTotal.Value != period.ExpectedBookSales
                || read.View.Metrics.ComplianceBase.Value != period.SourceComplianceBase || read.View.Metrics.Target != period.Target))
                throw new InvalidOperationException("The latest completed month does not reconcile with the supplied workbook.");
            if (read.View.ControlUpdatedAt?.Date != input.Cutoff.ToDateTime(TimeOnly.MinValue).Date)
                throw new InvalidOperationException("The financial cutoff changed to the import date.");
            var details = await dashboard.Sales(period.Month, read.View.Fingerprint, null, null, 1, 10, ct, true);
            if (details.TotalCount != read.View.SalesRows) throw new InvalidOperationException("Dashboard detail count mismatch.");
            foreach (var state in period.Month == "2026-10" ? SalesControlEngine.Statuses : [])
            {
                var rows = await dashboard.Control(period.Month, read.View.Fingerprint, 1, 10, ct, true, state);
                if (rows.Items.Any(r => r.Row.Status != state)) throw new InvalidOperationException("Control status drilldown mismatch.");
            }
            results.Add(new { period.Month, read.View.SourceThrough, read.View.Metrics, read.View.SalesRows,
                read.View.ControlRows, warnings = read.View.Warnings.Select(w => new { w.Code, w.Count }).ToArray() });
        }
        if (await db.OpReportRecords.CountAsync(ct) != input.History.Length
            || await db.Set<SalesControlEntry>().CountAsync(ct) != input.Control.Select(c => c.Op.Trim()).Distinct().Count())
            throw new InvalidOperationException("The historical or control row count changed.");
        // Compare every displayed traffic field against the independently supplied
        // manifest, rather than validating only counts or the first page.
        var trafficSummary = await traffic.SourceSummary(ct) ?? throw new InvalidOperationException("Missing traffic source summary.");
        var expectedTraffic = input.Traffic.GroupBy(r => r.Op.Trim(), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToArray());
        var visible = new Dictionary<string, TraficoRowDto>(StringComparer.Ordinal);
        for (var page = 1; ; page++)
        {
            var part = await traffic.Page(null, null, null, null, page, 100, ct);
            foreach (var row in part.Items) visible.Add(row.Op, row);
            if (page * 100 >= part.TotalCount) break;
        }
        var checkedTrafficFields = 0;
        foreach (var (op, parts) in expectedTraffic.Where(pair => visible.ContainsKey(pair.Key)))
        {
            var actual = visible[op];
            string Text(Func<ImportTraffic, string> select, bool includeEmpty = false) { var values = parts.Select(select).Where(s => includeEmpty || !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).ToArray(); return values.Length > 1 ? "Ver partidas" : values.FirstOrDefault() ?? ""; }
            decimal? Number(Func<ImportTraffic, decimal?> select) { var values = parts.Select(select).Where(v => v.HasValue).Distinct().ToArray(); return values.Length == 1 ? values[0] : null; }
            decimal? Total(ImportTraffic r) => decimal.TryParse(r.Original.GetValueOrDefault("I"), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
            void Check(string field, object? expected, object? value)
            {
                if (actual.ManualFields.Contains(field) || field == "orderValue" && actual.ManualFields.Any(f => f is "quantity" or "unitPrice")) return;
                if (!Equals(expected, value)) throw new InvalidOperationException($"Traffic source mismatch: OP {op}, field {field}.");
                checkedTrafficFields++;
            }
            Check("client", Text(r => r.Client), actual.Values.Client);
            Check("reference", Text(r => r.Reference), actual.Values.Reference);
            Check("executive", Text(r => r.Executive), actual.Values.Executive);
            Check("quantity", Number(r => r.Quantity), actual.Values.Quantity);
            Check("unitPrice", Number(r => r.UnitPrice), actual.Values.UnitPrice);
            Check("orderValue", Number(Total), actual.Values.OrderValue);
            var dates = parts.Select(r => r.Delivery).Where(d => d.HasValue).Distinct().ToArray();
            var controlDates = input.Control.Where(r => r.Op.Trim() == op).Select(r => r.Delivery).Where(d => d.HasValue).Distinct().ToArray();
            Check("delivery", dates.Length == 1 ? dates[0] : dates.Length == 0 && controlDates.Length == 1 ? controlDates[0] : null, actual.Values.Delivery);
            var states = parts.Select(r => r.Status ?? "POR CONFIRMAR").Distinct().ToArray();
            if (actual.Status == (states.Length == 1 ? states[0] : "POR CONFIRMAR"))
            {
                var raw = Text(r => r.SourceStatus, true);
                Check("status", raw.Length == 0 ? "Sin estado en el informe" : raw, actual.DisplayStatus);
            }
        }
        var pendingTraffic = new List<TraficoSourceIssue>();
        for (var page = 1; ; page++)
        {
            var part = await traffic.SourceIssues(page, 100, ct); pendingTraffic.AddRange(part.Items);
            if (page * 100 >= part.TotalCount) break;
        }
        if (trafficSummary.SourceRows != input.Traffic.Length || trafficSummary.SourceOrders != expectedTraffic.Count
            || trafficSummary.SourceOrders != trafficSummary.TrackedSourceOrders + trafficSummary.PendingOrders
            || pendingTraffic.Sum(p => p.Rows.Length) != trafficSummary.PendingRows
            || !pendingTraffic.Select(p => p.Op).Order().SequenceEqual(expectedTraffic.Keys.Except(visible.Keys).Order()))
            throw new InvalidOperationException("Traffic source coverage mismatch.");
        foreach (var issue in pendingTraffic) foreach (var row in issue.Rows)
        {
            var original = input.Traffic.Single(r => r.Op.Trim() == issue.Op && r.Row == row.Row && r.Sheet == row.Sheet);
            if (row.Client != original.Client || row.Reference != original.Reference || row.Executive != original.Executive
                || row.Quantity != original.Quantity || row.UnitPrice != original.UnitPrice || row.ManagerIngress != original.ManagerIngress
                || row.Delivery != original.Delivery || row.SourceStatus != original.SourceStatus
                || row.Original.GetValueOrDefault("B") != original.Original.GetValueOrDefault("B"))
                throw new InvalidOperationException("Unincorporated traffic source content mismatch.");
        }
        foreach (var literal in trafficSummary.Statuses.Take(2).Select(s => s.Status))
        {
            var filtered = await traffic.Page(null, null, null, null, 1, 100, ct, sourceStatus: literal);
            var expected = expectedTraffic.Count(pair => visible.ContainsKey(pair.Key) && pair.Value.Select(r => r.SourceStatus).Distinct().SequenceEqual([literal]));
            if (filtered.TotalCount != expected) throw new InvalidOperationException("Traffic source status filter mismatch.");
        }
        var trafficAll = await traffic.DeliveryResults(null, null, ct);
        if (trafficAll.Length != visible.Count) throw new InvalidOperationException("Dashboard traffic scope mismatch.");
        var trafficGroups = trafficAll.GroupBy(r => r.DisplayStatus, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToArray();
        foreach (var selected in new[] { trafficGroups.Take(1).Select(g => g.Key).ToArray(), trafficGroups.Skip(7).Select(g => g.Key).ToArray() }.Where(s => s.Length > 0))
        {
            var detail = await traffic.Page(null, null, null, null, 1, 100, ct, displayStatuses: selected);
            if (detail.TotalCount != trafficAll.Count(r => selected.Contains(r.DisplayStatus)) || detail.Items.Any(r => !selected.Contains(r.DisplayStatus)))
                throw new InvalidOperationException("Traffic chart drilldown does not reconcile with its segments.");
        }
        if (tx is not null) await tx.CommitAsync(ct);
        return new { status = "verified", originalFiles = sourceHashes.Length, verifiedRows, periods = results,
            traffic = new { trafficSummary, displayedOrders = visible.Count, checkedFields = checkedTrafficFields, allSourceRowsAccountedFor = true },
            sourceChecksumsPreserved = true, exactSourceRowsPreserved = true, octoberReconciled = true, statusDrilldownsVerified = true };
    }

    // Private operation context with the owner's actual database permissions.
    // No HTTP listener, authentication ticket or user record is created.
    private sealed class OperationUser(CurrentUserInfo value) : ICurrentUserService
    {
        public Task<CurrentUserInfo?> GetCurrentAsync(CancellationToken cancellationToken = default) => Task.FromResult<CurrentUserInfo?>(value);
        public Task<bool> HasPermissionAsync(string code, CancellationToken cancellationToken = default) => Task.FromResult(value.Permissions.Contains(code));
    }
}
