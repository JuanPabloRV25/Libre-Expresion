using Portal.Application.Commercial.Reports;
using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.SalesDashboard;

namespace Portal.UnitTests;

public sealed class SalesDashboardEngineTests
{
    [Fact]
    public void Cancelled_empty_invoice_stays_in_detail_without_blocking_the_monthly_target_calculation()
    {
        var cancelled = Sale(null, "cancelled", line: "", seller: "") with { Date = null, SourceMonth = "2026-10", CancellationEvidence = "Anulación explícita del documento" };
        var result = Calculate([Sale(120), cancelled], Settings(target: 100, excluded: ["Otra línea"]));
        Assert.Equal(120m, result.Metrics.ComplianceBase.Value);
        Assert.Equal(1.2m, result.Metrics.Compliance); Assert.Equal(20m, result.Metrics.Difference);
        var detail = result.Facts.Single(f => f.Sale.Number == "cancelled");
        Assert.False(detail.Included); Assert.Null(detail.Sale.Amount); Assert.Null(detail.Sale.Date);
        Assert.Contains("Documento anulado", detail.Reason);
        Assert.DoesNotContain(result.Warnings, w => w.Code is "SALES_MISSING_AMOUNT" or "COMPLIANCE_UNASSIGNED_LINE");
        Assert.Contains(result.Warnings, w => w.Code == "EXCLUDED_CANCELLED_DOCUMENTS" && w.Count == 1);
    }

    [Fact]
    public void Imported_monthly_period_preserves_backdated_adjustments_and_missing_original_dates()
    {
        var rows = new[] { Sale(100) with { SourceMonth = "2026-10" },
            Sale(-15, "credit", "NCNR") with { SourceMonth = "2026-10", Date = new(2026, 8, 12) },
            Sale(20, "undated") with { SourceMonth = "2026-10", Date = null },
            Sale(999, "other-period") with { SourceMonth = "2026-09" } };
        var result = Calculate(rows);
        Assert.Equal(105m, result.Metrics.SalesTotal.Value);
        Assert.Equal(105m, result.Metrics.ComplianceBase.Value);
        Assert.Equal(3, result.Facts.Count(f => f.Included));
        Assert.Contains(result.Warnings, w => w.Code == "IMPORTED_PERIOD_ADJUSTMENTS" && w.Count == 2);
        Assert.Equal(new DateOnly(2026, 8, 12), result.Facts.Single(f => f.Sale.Number == "credit").Sale.Date);
        Assert.Null(result.Facts.Single(f => f.Sale.Number == "undated").Sale.Date);
        Assert.DoesNotContain(result.Warnings, w => w.Code == "SALES_MISSING_DATE");
    }

    [Fact]
    public void Missing_imported_amount_keeps_known_sales_and_unaffected_advisor_totals()
    {
        var result = Calculate([Sale(80, seller: "Asesor A") with { SourceMonth = "2026-10" },
            Sale(null, "missing", seller: "Asesor A") with { SourceMonth = "2026-10" },
            Sale(30, "known", seller: "Asesor B") with { SourceMonth = "2026-10" }]);
        Assert.Null(result.Metrics.SalesTotal.Value);
        Assert.Equal(110m, result.Metrics.SalesTotal.KnownSubtotal);
        Assert.Equal(30m, result.Sellers.Single(s => s.Name == "Asesor B").SalesTotal.Value);
        Assert.Equal(80m, result.Sellers.Single(s => s.Name == "Asesor A").SalesTotal.KnownSubtotal);
        Assert.Equal(3, result.Facts.Length);
    }

    private static readonly Guid ReportA = Guid.Parse("91000000-0000-0000-0000-000000000001");
    private static readonly Guid ReportB = Guid.Parse("91000000-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset Cutoff = new(2026, 10, 26, 15, 0, 0, TimeSpan.Zero);
    private static DashboardSettingsDto Settings(string month = "2026-10", Guid[]? ids = null,
        decimal? target = 100, DashboardSellerTarget[]? sellerTargets = null, string[]? excluded = null) =>
        new(month, 0, ids ?? [ReportA], target, sellerTargets ?? [], excluded ?? [], null);
    private static DashboardSale Sale(decimal? amount = 40, string number = "0001", string type = "FE01",
        string line = "Línea ficticia", string seller = "Asesora ficticia") =>
        new(ReportA, "Informe ficticio A", Guid.NewGuid().ToString(), type, number, new(2026, 10, 12),
            "Cliente ficticio", "00123", line, seller, amount, false);
    private static ControlRow Order(decimal? pending = 100, ControlForecast[]? forecasts = null,
        string op = "00123", string status = "Planta") => new(Guid.NewGuid(), op, 1, status, "",
        forecasts ?? [], new(new(2026, 10, 1), new("Cliente ficticio", "Referencia ficticia", "P1",
            "Asesora ficticia", null, 10, 10, 100, null), [], [], pending is null ? null : 100 - pending,
            pending, null, [], true), Cutoff);
    private static DashboardResult Calculate(DashboardSale[] sales, DashboardSettingsDto? settings = null,
        ControlRow[]? orders = null, bool hasControl = false, bool current = true, DateTimeOffset? cutoff = null)
    {
        var value = settings ?? Settings();
        return SalesDashboardEngine.Calculate(value,
            value.MonthlyIds.Select(id => new DashboardSource(id, "Fuente ficticia", 1, Cutoff)).ToArray(),
            sales, orders ?? [], cutoff ?? Cutoff, hasControl, current, projectionCovered: true);
    }

    [Fact]
    public void No_selected_source_is_unknown_but_a_selected_empty_report_is_a_known_zero()
    {
        var absent = Calculate([], Settings(ids: []));
        Assert.Null(absent.Metrics.SalesTotal.Value);
        Assert.False(absent.Metrics.SalesTotal.Complete);
        Assert.Null(absent.Metrics.Pending.Value);
        Assert.Null(absent.Metrics.Forecast.Value);
        Assert.Null(absent.Metrics.ClosureProjected);
        var empty = Calculate([]);
        Assert.Equal(0m, empty.Metrics.SalesTotal.Value);
        Assert.Equal(0m, empty.Metrics.Compliance);
        Assert.True(empty.Metrics.SalesTotal.Complete);
    }

    [Fact]
    public void A_missing_amount_does_not_become_zero_and_known_signed_rows_remain_visible()
    {
        var result = Calculate([Sale(70), Sale(-10, "0002"), Sale(null, "0003")]);
        Assert.Null(result.Metrics.SalesTotal.Value);
        Assert.Equal(60m, result.Metrics.SalesTotal.KnownSubtotal);
        Assert.Equal(1, result.Metrics.SalesTotal.MissingCount);
        Assert.Null(result.Metrics.Compliance);
        Assert.Equal(3, Assert.Single(result.Sellers).Rows);
        Assert.Equal(60m, Assert.Single(result.Lines).SalesTotal.KnownSubtotal);
    }

    [Fact]
    public void A_real_zero_is_complete_and_signed_notes_are_not_reinterpreted()
    {
        var zero = Calculate([Sale(0)]);
        Assert.Equal(0m, zero.Metrics.SalesTotal.Value);
        Assert.Equal(0, zero.Metrics.SalesTotal.MissingCount);
        var signed = Calculate([Sale(80), Sale(-10, "N1", "NCNR"), Sale(-20, "N2", "NE01"), Sale(5, "N3", "OTRO")]);
        Assert.Equal(55m, signed.Metrics.SalesTotal.Value);
    }

    [Fact]
    public void Date_filter_uses_year_and_month_without_contamination_from_other_periods()
    {
        var result = Calculate([Sale(40), Sale(null, "last-year") with { Date = new(2025, 10, 12) },
            Sale(900, "next-month") with { Date = new(2026, 11, 1) }]);
        Assert.Equal(40m, result.Metrics.SalesTotal.Value);
        Assert.True(result.Metrics.SalesTotal.Complete);
        Assert.Single(result.Facts, f => f.Included);
        Assert.Equal(2, result.Facts.Count(f => !f.Included && f.Reason.Contains("fuera")));
    }

    [Fact]
    public void Missing_date_is_not_assigned_to_the_selected_period_even_when_amount_is_known()
    {
        var result = Calculate([Sale(40), Sale(90, "undated") with { Date = null }]);
        Assert.Null(result.Metrics.SalesTotal.Value);
        Assert.Equal(40m, result.Metrics.SalesTotal.KnownSubtotal);
        Assert.Equal(1, result.Metrics.SalesTotal.MissingCount);
        Assert.False(result.Facts.Single(f => f.Sale.Number == "undated").Included);
        var both = Calculate([Sale(null) with { Date = null }]);
        Assert.Equal(1, both.Metrics.SalesTotal.MissingCount);
    }

    [Fact]
    public void Explicit_and_known_type_remissions_never_add_to_final_monthly_sales()
    {
        var result = Calculate([Sale(40), Sale(200, "R1") with { IsRemission = true },
            Sale(200, "R2", "RM01"), Sale(null, "R3", "RM02") with { Date = null }]);
        Assert.Equal(40m, result.Metrics.SalesTotal.Value);
        Assert.Equal(3, result.Facts.Count(f => !f.Included));
        Assert.Equal(3, result.Warnings.Single(w => w.Code == "EXCLUDED_REMISSIONS").Count);
    }

    [Fact]
    public void Excluded_lines_change_only_the_target_base_and_keep_signed_sales_total()
    {
        var result = Calculate([Sale(80), Sale(30, "0002", line: " línea apartada "),
            Sale(-10, "0003", line: "LÍNEA APARTADA")], Settings(target: 200, excluded: ["Línea apartada"]));
        Assert.Equal(100m, result.Metrics.SalesTotal.Value);
        Assert.Equal(80m, result.Metrics.ComplianceBase.Value);
        Assert.Equal(0.4m, result.Metrics.Compliance);
        Assert.Equal(-120m, result.Metrics.Difference);
        Assert.Single(result.Facts, f => f.InComplianceBase);
        Assert.Equal(20m, result.Lines.Single(l => l.Name.Equals("línea apartada", StringComparison.OrdinalIgnoreCase)).SalesTotal.Value);
    }

    [Fact]
    public void Unassigned_names_group_and_drill_down_consistently_without_inventing_a_target()
    {
        var result = Calculate([Sale(40, line: " ", seller: ""), Sale(-5, "0002", line: "", seller: " ")]);
        Assert.Equal(SalesDashboardEngine.Unassigned, Assert.Single(result.Sellers).Name);
        Assert.Equal(SalesDashboardEngine.Unassigned, Assert.Single(result.Lines).Name);
        Assert.All(result.Facts, f => Assert.Equal(SalesDashboardEngine.Unassigned, f.Sale.Seller));
        Assert.Equal(35m, result.Metrics.SalesTotal.Value);
        Assert.Null(Assert.Single(result.Sellers).Compliance);
    }

    [Fact]
    public void Missing_line_with_exclusion_rules_makes_only_the_compliance_base_incomplete()
    {
        var result = Calculate([Sale(40), Sale(20, "0002", line: "")], Settings(excluded: ["Otra línea"]));
        Assert.Equal(60m, result.Metrics.SalesTotal.Value);
        Assert.Null(result.Metrics.ComplianceBase.Value);
        Assert.Equal(40m, result.Metrics.ComplianceBase.KnownSubtotal);
        Assert.Equal(1, result.Metrics.ComplianceBase.MissingCount);
        Assert.Null(result.Metrics.Compliance);
    }

    [Fact]
    public void Compliance_is_a_ratio_of_totals_and_seller_targets_are_independent()
    {
        var result = Calculate([Sale(50, seller: "Asesora A"), Sale(300, "0002", seller: "Asesora B")],
            Settings(target: 1000, sellerTargets: [new("Asesora A", 100), new("Asesora B", 750), new("Asesora C", 20)]));
        Assert.Equal(0.35m, result.Metrics.Compliance);
        Assert.Equal(0.5m, result.Sellers.Single(s => s.Name == "Asesora A").Compliance);
        Assert.Equal(0.4m, result.Sellers.Single(s => s.Name == "Asesora B").Compliance);
        Assert.Equal(0m, result.Sellers.Single(s => s.Name == "Asesora C").Compliance);
        Assert.Equal(0, result.Sellers.Single(s => s.Name == "Asesora C").Rows);
    }

    [Fact]
    public void Zero_and_null_targets_have_no_compliance_percentage_or_misleading_gap()
    {
        foreach (decimal? target in new decimal?[] { null, 0 })
        {
            var result = Calculate([Sale()], Settings(target: target, sellerTargets: [new("Asesora ficticia", target)]));
            Assert.Null(result.Metrics.Compliance);
            Assert.Null(result.Metrics.Difference);
            Assert.Null(Assert.Single(result.Sellers).Compliance);
        }
    }

    [Fact]
    public void Equal_amounts_in_distinct_documents_and_legitimate_parts_are_not_deduplicated()
    {
        var row = Sale(25);
        var result = Calculate([row, row with { RowKey = "legitimate-part" }, Sale(25, "0002")]);
        Assert.Equal(75m, result.Metrics.SalesTotal.Value);
        Assert.Equal(3, result.Facts.Length);
    }

    [Fact]
    public void Identical_document_multisets_collapse_cross_report_copies_with_all_provenance()
    {
        var first = Sale(25); var second = first with { RowKey = "part-two" };
        var copy1 = first with { ReportId = ReportB, ReportName = "Informe ficticio B", RowKey = "copy-1", DocumentType = " F01 " };
        var copy2 = second with { ReportId = ReportB, ReportName = "Informe ficticio B", RowKey = "copy-2", DocumentType = "F01" };
        var result = Calculate([copy2, first, copy1, second], Settings(ids: [ReportB, ReportA]));
        Assert.Equal(50m, result.Metrics.SalesTotal.Value);
        Assert.Equal(2, result.Facts.Length);
        Assert.All(result.Facts, f => Assert.Equal(2, f.Provenance.Length));
        Assert.Equal(2, result.Warnings.Single(w => w.Code == "CROSS_REPORT_DUPLICATES").Count);
        Assert.Contains(result.Facts.SelectMany(f => f.Provenance), p => p.RowKey == "copy-2" && p.ReportId == ReportB);
    }

    [Fact]
    public void Decimal_scale_does_not_turn_identical_money_into_a_document_conflict()
    {
        var row = Sale(25.00m);
        var result = Calculate([row, row with { ReportId = ReportB, Amount = 25m }], Settings(ids: [ReportA, ReportB]));
        Assert.Equal(25m, result.Metrics.SalesTotal.Value);
    }

    [Fact]
    public void Partial_document_overlap_and_changed_parts_are_rejected_instead_of_picking_a_report()
    {
        var first = Sale(25); var second = first with { RowKey = "part-two", Amount = 30, Op = "00456" };
        var settings = Settings(ids: [ReportA, ReportB]);
        Assert.Throws<ReportValidationException>(() => Calculate([first, second, first with { ReportId = ReportB }], settings));
        Assert.Throws<ReportValidationException>(() => Calculate([first, first with { ReportId = ReportB, Amount = 40 }], settings));
        Assert.Throws<ReportValidationException>(() => Calculate([first, first with { ReportId = ReportB, Date = new(2026, 10, 13) }], settings));
    }

    [Fact]
    public void The_same_document_number_in_a_different_year_or_type_is_not_an_overlap()
    {
        var row = Sale(40);
        var result = Calculate([row, row with { ReportId = ReportB, Date = new(2025, 10, 12) },
            row with { ReportId = ReportB, DocumentType = "NCNR", Amount = -5 }], Settings(ids: [ReportA, ReportB]));
        Assert.Equal(35m, result.Metrics.SalesTotal.Value);
        Assert.Equal(3, result.Facts.Length);
    }

    [Fact]
    public void Incomplete_document_identity_in_several_reports_keeps_rows_and_marks_total_incomplete()
    {
        var row = Sale(40, number: "");
        var result = Calculate([row, row with { ReportId = ReportB }], Settings(ids: [ReportA, ReportB]));
        Assert.Null(result.Metrics.SalesTotal.Value);
        Assert.Equal(80m, result.Metrics.SalesTotal.KnownSubtotal);
        Assert.Equal(2, result.Metrics.SalesTotal.MissingCount);
        Assert.Equal(2, result.Facts.Length);
        Assert.Contains(result.Warnings, w => w.Code == "DOCUMENT_IDENTITY_INCOMPLETE");
    }

    [Fact]
    public void A_monthly_row_with_multiple_ops_is_counted_once_without_an_artificial_allocation()
    {
        var result = Calculate([Sale(80) with { Op = "00123, 00456" }], orders: [Order(20), Order(30, op: "00456")], hasControl: true);
        Assert.Equal(80m, result.Metrics.SalesTotal.Value);
        Assert.Equal(50m, result.Metrics.Pending.Value);
        Assert.Equal(80m, result.Metrics.ClosureProjected);
        Assert.Single(result.Facts);
    }

    [Fact]
    public void Pending_preserves_negative_balances_and_unknowns_with_state_subtotals()
    {
        var result = Calculate([Sale()], orders: [Order(100), Order(-20, op: "00456"), Order(null, op: "00789", status: "Inventario")], hasControl: true);
        Assert.Null(result.Metrics.Pending.Value);
        Assert.Equal(80m, result.Metrics.Pending.KnownSubtotal);
        Assert.Equal(1, result.Metrics.Pending.MissingCount);
        Assert.Equal(80m, result.States.Single(s => s.Status == "Planta").Pending.Value);
        Assert.Null(result.States.Single(s => s.Status == "Inventario").Pending.Value);
        Assert.Null(result.Metrics.Forecast.Value);
        Assert.Null(result.Metrics.ClosureProjected);
    }

    [Fact]
    public void Projected_closure_adds_only_sales_and_the_selected_manual_forecast()
    {
        var result = Calculate([Sale(40)], orders: [Order(100, [new("2026-10", 30), new("2026-11", 60)]),
            Order(-20, op: "00456")], hasControl: true);
        Assert.Equal(80m, result.Metrics.Pending.Value);
        Assert.Equal(30m, result.Metrics.Forecast.Value);
        Assert.Equal(70m, result.Metrics.ClosureProjected);
        Assert.True(result.CanProject);
        Assert.Contains(result.Warnings, w => w.Code == "FORECAST_ESTIMATE");
    }

    [Fact]
    public void Forecast_over_all_months_is_not_capped_to_make_the_selected_month_look_valid()
    {
        var result = Calculate([Sale(40)], orders: [Order(100, [new("2026-10", 60), new("2026-11", 50)]),
            Order(20, [new("2026-10", 5)], op: "00456")], hasControl: true);
        Assert.Null(result.Metrics.Forecast.Value);
        Assert.Equal(5m, result.Metrics.Forecast.KnownSubtotal);
        Assert.Equal(1, result.Metrics.Forecast.MissingCount);
        Assert.Null(result.Metrics.ClosureProjected);
        var invalid = result.Orders.Single(o => o.Row.Op == "00123");
        Assert.False(invalid.ForecastValid);
        Assert.Null(invalid.ForecastAmount);
        Assert.Equal(60m, invalid.Row.Forecast.Single(f => f.Month == "2026-10").Amount);
    }

    [Fact]
    public void A_negative_pending_is_preserved_but_does_not_support_a_positive_forecast()
    {
        var result = Calculate([Sale(40)], orders: [Order(-10, [new("2026-10", 1)])], hasControl: true);
        Assert.Equal(-10m, result.Metrics.Pending.Value);
        Assert.Null(result.Metrics.Forecast.Value);
        Assert.Null(result.Metrics.ClosureProjected);
    }

    [Fact]
    public void Duplicate_or_invalid_forecast_months_are_visible_and_never_summed_as_valid()
    {
        foreach (var forecast in new ControlForecast[][] {
            [new("2026-10", 10), new("2026-10", 10)], [new("2026-13", 10)], [new("2026-10", -1)] })
        {
            var result = Calculate([Sale()], orders: [Order(100, forecast)], hasControl: true);
            Assert.Null(result.Metrics.Forecast.Value);
            Assert.False(Assert.Single(result.Orders).ForecastValid);
            Assert.NotEmpty(Assert.Single(result.Orders).Reason);
        }
    }

    [Fact]
    public void Stale_control_does_not_yield_a_projected_closure_even_when_amounts_are_known()
    {
        var result = Calculate([Sale()], orders: [Order(100, [new("2026-10", 10)])], hasControl: true, current: false);
        Assert.Equal(10m, result.Metrics.Forecast.Value);
        Assert.False(result.CanProject);
        Assert.Null(result.Metrics.ClosureProjected);
        Assert.Contains(result.Warnings, w => w.Code == "CONTROL_SOURCES_STALE");
    }

    [Fact]
    public void Bogota_cutoff_month_controls_projection_and_prevents_using_current_balances_as_history()
    {
        var beforeBogotaNovember = new DateTimeOffset(2026, 11, 1, 3, 0, 0, TimeSpan.Zero);
        var october = Calculate([Sale()], orders: [Order(100, [new("2026-10", 10)])], hasControl: true, cutoff: beforeBogotaNovember);
        Assert.True(october.CanProject);
        var november = Calculate([Sale() with { Date = new(2026, 11, 1) }], Settings("2026-11"),
            [Order(100, [new("2026-11", 10)])], true, cutoff: beforeBogotaNovember);
        Assert.False(november.CanProject);
        Assert.Null(november.Metrics.ClosureProjected);
        var novemberCutoff = beforeBogotaNovember.AddHours(3);
        var current = Calculate([Sale() with { Date = new(2026, 11, 1) }], Settings("2026-11"),
            [Order(100, [new("2026-11", 10)])], true, cutoff: novemberCutoff);
        Assert.True(current.CanProject);
    }

    [Fact]
    public void A_control_without_a_cutoff_cannot_project_a_period()
    {
        var settings = Settings();
        var result = SalesDashboardEngine.Calculate(settings, [new(ReportA, "Fuente ficticia", 1, Cutoff)],
            [Sale()], [Order(100)], null, true, true);
        Assert.False(result.CanProject);
        Assert.Null(result.Metrics.ClosureProjected);
    }

    [Fact]
    public void Settings_trim_names_preserve_zero_and_require_unique_ids_and_names()
    {
        var result = SalesDashboardEngine.Normalize("2026-10", new(0, [ReportB, ReportA], 0,
            [new(" Asesora ficticia ", 12.50m)], [" Línea ficticia "]));
        Assert.Equal("Asesora ficticia", Assert.Single(result.SellerTargets).Seller);
        Assert.Equal("Línea ficticia", Assert.Single(result.ExcludedLines));
        Assert.Equal(0m, result.Target);
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize("2026-10", result with { MonthlyIds = [ReportA, ReportA] }));
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize("2026-10", result with { ExcludedLines = [" Línea ", "LÍNEA"] }));
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize("2026-10", result with { SellerTargets = [new(" Asesora ", 10), new("ASESORA", 20)] }));
    }

    [Theory]
    [InlineData("2026-13")]
    [InlineData("2026-1")]
    [InlineData("1999-12")]
    [InlineData("2101-01")]
    public void Invalid_months_are_rejected(string month) => Assert.Throws<ReportValidationException>(() =>
        SalesDashboardEngine.Normalize(month, new(0, [], null, [], [])));

    [Fact]
    public void Settings_reject_negative_excess_precision_and_unbounded_lists()
    {
        var value = new DashboardSettingsSave(0, [], null, [], []);
        foreach (var target in new[] { -1m, 0.001m, 1000000000000000m })
            Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize("2026-10", value with { Target = target }));
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize("2026-10", value with { MonthlyIds = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray() }));
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize("2026-10", value with { SellerTargets = Enumerable.Range(0, 121).Select(i => new DashboardSellerTarget("Asesora " + i, 1)).ToArray() }));
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize("2026-10", value with { ExcludedLines = Enumerable.Range(0, 121).Select(i => "Línea " + i).ToArray() }));
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize("2026-10", value with { MonthlyIds = [Guid.Empty] }));
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize("2026-10", value with { Version = -1 }));
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize("2026-10", value with { ExcludedLines = ["línea\ninválida"] }));
    }

    [Fact]
    public void Inputs_must_match_selected_sources_and_have_one_control_entry_per_op()
    {
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Calculate(Settings(), [], [Sale()], [], null, false, false));
        Assert.Throws<ReportValidationException>(() => Calculate([Sale() with { ReportId = ReportB }]));
        Assert.Throws<ReportValidationException>(() => Calculate([], orders: [Order(), Order()], hasControl: true));
    }

    [Fact]
    public void Null_configuration_fields_and_forecast_months_fail_without_null_reference_errors()
    {
        var value = new DashboardSettingsSave(0, [], null, [], []);
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize(null!, value));
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize("2026-10", value with { MonthlyIds = null! }));
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize("2026-10", value with { SellerTargets = [null!] }));
        Assert.Throws<ReportValidationException>(() => SalesDashboardEngine.Normalize("2026-10", value with { ExcludedLines = [null!] }));
        Assert.Throws<ReportValidationException>(() => Calculate([null!]));
        foreach (var forecasts in new ControlForecast[][] { [null!], [new(null!, 10)] })
        {
            var result = Calculate([Sale()], orders: [Order(100, forecasts)], hasControl: true);
            Assert.False(Assert.Single(result.Orders).ForecastValid);
            Assert.Null(result.Metrics.Forecast.Value);
        }
    }

    [Fact]
    public void Null_optional_source_text_is_normalized_without_losing_its_provenance()
    {
        var result = Calculate([Sale() with { Number = null!, DocumentType = null!, Seller = null!, Line = null!, Client = null!, Op = null! }]);
        Assert.Equal(40m, result.Metrics.SalesTotal.Value);
        var row = Assert.Single(result.Facts);
        Assert.Equal("", row.Sale.Number);
        Assert.Equal(SalesDashboardEngine.Unassigned, row.Sale.Line);
        Assert.Equal(ReportA, Assert.Single(row.Provenance).ReportId);
    }

    [Fact]
    public void Projection_requires_explicit_coverage_even_with_current_sources_and_valid_forecasts()
    {
        var result = SalesDashboardEngine.Calculate(Settings(), [new(ReportA, "Fuente ficticia", 1, Cutoff)],
            [Sale()], [Order(100, [new("2026-10", 10)])], Cutoff, true, true);
        Assert.Null(result.Metrics.ClosureProjected);
        Assert.False(result.CanProject);
        Assert.Contains(result.Warnings, w => w.Code == "PROJECTION_NOT_RECONCILED");
    }

    private static ControlDocument Document(decimal? amount = 40, string number = "0001", string type = "FE01") =>
        new(ReportB, "RMFC ficticio", "rmfc-part", "00123", type, number, new(2026, 10, 12),
            "Cliente ficticio", "Referencia ficticia", 1, amount, "");

    [Fact]
    public void Coverage_compares_documents_from_different_files_without_requiring_identical_row_layouts()
    {
        var facts = Calculate([Sale(80) with { Op = "00123, 00456" }]).Facts;
        Assert.True(SalesDashboardEngine.ProjectionCovered(facts,
            [Document(30, type: "F01"), Document(50) with { Op = "00456", RowKey = "part-two" }], "2026-10"));
        Assert.Equal("00123, 00456", Assert.Single(facts).Sale.Op);
    }

    [Fact]
    public void Coverage_uses_deduplicated_monthly_and_rmfc_documents_and_preserves_legitimate_parts()
    {
        var sale = Sale(40);
        var facts = Calculate([sale, sale with { ReportId = ReportB }], Settings(ids: [ReportA, ReportB])).Facts;
        var document = Document();
        Assert.True(SalesDashboardEngine.ProjectionCovered(facts,
            [document, document with { ReportId = ReportA, RowKey = "copy" }], "2026-10"));
        Assert.False(SalesDashboardEngine.ProjectionCovered(facts,
            [document, document with { RowKey = "real-second-part" }], "2026-10"));
    }

    [Fact]
    public void Coverage_is_bidirectional_and_cannot_hide_extra_documents_or_preserve_only_a_net_total()
    {
        var facts = Calculate([Sale()]).Facts;
        Assert.False(SalesDashboardEngine.ProjectionCovered(facts, [], "2026-10"));
        Assert.False(SalesDashboardEngine.ProjectionCovered(facts, [Document(), Document(0, "extra")], "2026-10"));
        Assert.False(SalesDashboardEngine.ProjectionCovered(facts, [Document(40, "other")], "2026-10"));
        Assert.False(SalesDashboardEngine.ProjectionCovered(facts, [Document(-40)], "2026-10"));
        Assert.False(SalesDashboardEngine.ProjectionCovered(facts, [Document() with { Date = new(2026, 10, 13) }], "2026-10"));
    }

    [Fact]
    public void Coverage_does_not_strip_document_leading_zeroes_or_assign_unlinked_invoices_to_an_op()
    {
        var facts = Calculate([Sale()]).Facts;
        Assert.False(SalesDashboardEngine.ProjectionCovered(facts, [Document(number: "1")], "2026-10"));
        Assert.False(SalesDashboardEngine.ProjectionCovered(facts, [Document() with { Op = " " }], "2026-10"));
    }

    [Fact]
    public void Coverage_rejects_missing_values_unknown_financial_types_and_conflicting_rmfc_copies()
    {
        var facts = Calculate([Sale()]).Facts;
        foreach (var document in new[] { Document(null), Document() with { Date = null },
            Document(type: "OTRO"), Document(number: "") })
            Assert.False(SalesDashboardEngine.ProjectionCovered(facts, [document], "2026-10"));
        Assert.False(SalesDashboardEngine.ProjectionCovered(Calculate([Sale(null)]).Facts, [Document()], "2026-10"));
        Assert.False(SalesDashboardEngine.ProjectionCovered(Calculate([Sale() with { Date = null }]).Facts, [Document()], "2026-10"));
        Assert.False(SalesDashboardEngine.ProjectionCovered(facts,
            [Document(), Document(50) with { ReportId = ReportA }], "2026-10"));
    }

    [Fact]
    public void Coverage_ignores_known_other_periods_and_remissions_but_accepts_a_verified_zero()
    {
        var facts = Calculate([Sale(0), Sale(200, "other") with { Date = new(2026, 11, 1) },
            Sale(200, "remission", "RM01") with { Date = null }]).Facts;
        Assert.True(SalesDashboardEngine.ProjectionCovered(facts,
            [Document(0), Document(100, "last-year") with { Date = new(2025, 10, 12) },
                Document(90, "remission", "RM01") with { Date = null }], "2026-10"));
    }

    [Fact]
    public void Arithmetic_overflow_is_an_explicit_validation_failure_instead_of_a_false_total()
    {
        Assert.Throws<ReportValidationException>(() => Calculate([Sale(decimal.MaxValue), Sale(1, "0002")]));
    }
}
