using Portal.Application.Commercial.Rmfc;

namespace Portal.UnitTests;

public sealed partial class RmfcEngineTests
{
    private static readonly Guid Actor = Guid.Parse("90000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset SavedAt = new(2026, 10, 14, 12, 0, 0, TimeSpan.Zero);
    private static RmfcSourceRow Source(int n, string product = "PX-001", string document = "0042",
        decimal quantity = 4m, decimal partial = 12.50m) => new()
    {
        Id = Guid.Parse($"10000000-0000-0000-0000-{n:000000000000}"), ExcelRow = n + 1,
        McnProduct = product, ProNombre = "Caja de prueba", McnNumeDoc = document,
        McnVincula = "900001", VinNombre = "Cliente de prueba", McnTipoDoc = "RM01",
        McnFecha = new(2026, 10, 1), McnCantid = quantity, McnParciO = partial,
        SourceCells = new() { ["MCNPRODUCT"] = product, ["MCNNUMEDOC"] = document }
    };
    private static RmfcHistoryEntry History(int n, string code = "PX-001", string client = "Cliente de prueba") => new()
    {
        Id = Guid.Parse($"20000000-0000-0000-0000-{n:000000000000}"), Op = $"TEST-OP-{n}",
        ProductCode = code, Reference = "Caja de prueba", Product = "Caja de prueba", Client = client, Nit = "900001"
    };
    private static RmfcReportData Data(params RmfcSourceRow[] sources) => new()
    {
        OriginalRows = [.. sources], SourceRows = [.. sources], History = [History(1)]
    };
    private static RmfcPreparation Prepared(RmfcReportData data) => RmfcEngine.Prepare(data.SourceRows, data.History, data.Decisions);
    private static RmfcReportData Apply(RmfcReportData data, SaveRmfcReportRequest request) =>
        RmfcEngine.Apply(data, request, Actor, SavedAt, data.Audit.Count + 2);

    [Fact]
    public void CorrectingTextPreservesUneditedDecimalPrecisionEvenIfBrowserSentRoundedNumbers()
    {
        var source = Source(1, partial: 123456789012345.67m);
        var next = Apply(Data(source), new()
        {
            Action = "source", SourceRowId = source.Id, SourceFields = ["proNombre"],
            SourceValues = source with { ProNombre = "Referencia corregida", McnParciO = 123456789012345.7m }
        });
        Assert.Equal("Referencia corregida", next.SourceRows[0].ProNombre);
        Assert.Equal(source.McnParciO, next.SourceRows[0].McnParciO);
        Assert.Equal(source.McnParciO, next.Preparation!.Rows[0].Partial);
        Assert.Equal(source, next.OriginalRows[0]);
    }

    [Fact]
    public void EachProductDocumentCombinationUnifiesAndSumsInTheSameProcess()
    {
        var sources = new[] { Source(1, partial: .1m), Source(2, partial: .2m), Source(3, document: "0043", partial: 7m),
            Source(4, product: "PX-002", partial: 9m) };
        var result = RmfcEngine.Prepare(sources, []);
        Assert.Equal(3, result.Rows.Length);
        Assert.Equal(.3m, result.Rows.Single(r => r.SourceRowIds.Length == 2).Partial);
        Assert.Equal(sources.Sum(s => s.McnParciO), result.Rows.Sum(r => r.Partial));
        Assert.Equal(4, result.Rows.Sum(r => r.SourceRowIds.Length));
    }

    [Fact]
    public void ReorderingDoesNotReidentifyOrMoveDecisionsBetweenResultRows()
    {
        var sources = new[] { Source(1), Source(2), Source(3, document: "0043") };
        var a = RmfcEngine.Prepare(sources, []);
        var b = RmfcEngine.Prepare(sources.Reverse().ToArray(), []);
        Assert.Equal(a.Rows.Select(r => r.Id).Order(), b.Rows.Select(r => r.Id).Order());
    }

    [Fact]
    public void IncompleteKeysRemainIndividualIncludingConsecutiveInvoices()
    {
        var remittance = Source(1);
        var invoice = Source(2, product: "", partial: 0) with
        { ProNombre = "", VinNombre = "", McnVincula = "", McnTipoDoc = "FE01" };
        var invoice2 = invoice with { Id = Source(3).Id, ExcelRow = 4 };
        var result = RmfcEngine.Prepare([remittance, invoice, invoice2], [History(1)]);
        Assert.Equal(3, result.Rows.Length);
        var invoices = result.Rows.Where(r => r.DocumentType == "FE01").ToArray();
        Assert.Equal(2, invoices.Length);
        Assert.All(invoices, r =>
        {
            Assert.Equal("", r.Client); Assert.Equal("", r.Product); Assert.Equal("", r.Op);
            Assert.Equal(0m, r.Partial); Assert.Empty(r.CandidateIds); Assert.Single(r.SourceRowIds);
            Assert.Contains(r.Findings, f => f.Field == "productCode");
        });
    }

    [Fact]
    public void DocumentTypeAndClientAreNotUnapprovedAdditionalGroupingKeys()
    {
        var result = RmfcEngine.Prepare([Source(1), Source(2) with { McnTipoDoc = "FE01", VinNombre = "Otro cliente" }], []);
        var row = Assert.Single(result.Rows);
        Assert.Equal(25m, row.Partial);
        Assert.Equal("", row.Client); Assert.Equal("", row.DocumentType);
        Assert.Contains(row.Findings, f => f.Field == "client" && f.Code == "conflict");
        Assert.Contains(row.Findings, f => f.Field == "documentType" && f.Code == "conflict");
    }

    [Fact]
    public void EqualQuantitiesAreCopiedRatherThanSummed()
    {
        var row = Assert.Single(RmfcEngine.Prepare([Source(1, quantity: 4), Source(2, quantity: 4)], []).Rows);
        Assert.Equal(4m, row.Quantity);
        Assert.DoesNotContain(row.Findings, f => f.Field == "quantity");
    }

    [Fact]
    public void DifferentQuantitiesNeedAnExplicitHumanValueThatDoesNotResolveTheOp()
    {
        var data = Data(Source(1, quantity: 4), Source(2, quantity: 7));
        data.History.Add(History(2));
        var before = Assert.Single(Prepared(data).Rows);
        Assert.Null(before.Quantity);
        Assert.Contains(before.Findings, f => f.Field == "quantity");
        var saved = Apply(data, new() { Action = "quantity", RowId = before.Id, Quantity = 11 });
        var after = Assert.Single(Prepared(saved).Rows);
        Assert.Equal(11m, after.Quantity);
        Assert.DoesNotContain(after.Findings, f => f.Field == "quantity");
        Assert.Contains(after.Findings, f => f.Field == "op");
        Assert.Empty(data.Decisions.Quantities);
        Assert.Empty(data.Audit);
        var audit = Assert.Single(saved.Audit);
        Assert.Equal(Actor, audit.ActorId); Assert.Equal(SavedAt, audit.At); Assert.Equal(2, audit.Version);
    }

    [Fact]
    public void SinglePartOrEqualQuantitiesCannotBeChangedUsingTheGroupDecision()
    {
        var data = Data(Source(1));
        Assert.Throws<RmfcValidationException>(() => Apply(data,
            new() { Action = "quantity", RowId = Prepared(data).Rows[0].Id, Quantity = 90 }));
    }

    [Fact]
    public void AUniqueClientAndReferenceMatchIsChosenWithoutInventingAHumanDecision()
    {
        var data = Data(Source(1), Source(2));
        var row = Assert.Single(Prepared(data).Rows);
        Assert.Single(row.CandidateIds); Assert.Equal("TEST-OP-1", row.Op); Assert.Equal(History(1).Id, row.SelectedHistoryId);
        Assert.DoesNotContain(row.Findings, f => f.Field == "op");
        Assert.Empty(data.Decisions.Ops);
    }

    [Fact]
    public void CandidateEqualityNormalizesSpacesAndCaseButNotSignsAccentsOrDigits()
    {
        var source = Source(1) with { VinNombre = "  cliente   Ázul  ", ProNombre = "  caja-001  " };
        var matches = History(1, code: "OTHER", client: "CLIENTE ÁZUL") with { Reference = "CAJA-001", Product = "OTHER", Nit = "OTHER" };
        var clientDifference = History(2, client: "Diferente") with { Reference = "CAJA-001" };
        var accentDifference = History(3, client: "CLIENTE AZUL") with { Reference = "CAJA-001" };
        var punctuationDifference = History(4, client: "CLIENTE ÁZUL") with { Reference = "CAJA001" };
        var digitDifference = History(5, client: "CLIENTE ÁZUL") with { Reference = "CAJA-01" };
        var row = Assert.Single(RmfcEngine.Prepare([source],
            [matches, clientDifference, accentDifference, punctuationDifference, digitDifference]).Rows);
        Assert.Equal(new[] { matches.Id }, row.CandidateIds);
        Assert.Equal(matches.Op, row.Op);
    }

    [Fact]
    public void ProductCodeProductAndMatchesAcrossDifferentHistoricalRecordsCannotIdentifyAnOp()
    {
        var source = Source(1);
        var clientOnly = History(1) with { Reference = "Otra referencia" };
        var referenceOnly = History(2, client: "Otro cliente");
        var row = Assert.Single(RmfcEngine.Prepare([source], [clientOnly, referenceOnly]).Rows);
        Assert.Empty(row.CandidateIds); Assert.Empty(row.Op);
        Assert.Contains(row.Findings, f => f.Field == "op" && f.Code == "no_match");
    }

    [Theory]
    [InlineData("", "Caja de prueba")]
    [InlineData("Cliente de prueba", " ")]
    public void MissingNamesNeverActAsWildcards(string client, string reference)
    {
        var row = Assert.Single(RmfcEngine.Prepare([Source(1) with { VinNombre = client, ProNombre = reference }], [History(1)]).Rows);
        Assert.Empty(row.Op); Assert.Empty(row.CandidateIds);
        Assert.Contains(row.Findings, f => f.Code == "source_identity_incomplete");
    }

    [Theory]
    [InlineData("TEST-OP-2")]
    [InlineData("TEST-OP-1")]
    public void DuplicateHistoricalPairsRequireAnAuxiliarEvenIfOpNumbersAreEqual(string secondOp)
    {
        var row = Assert.Single(RmfcEngine.Prepare([Source(1)], [History(1), History(2) with { Op = secondOp }]).Rows);
        Assert.Equal(2, row.CandidateIds.Length); Assert.Empty(row.Op); Assert.Null(row.SelectedHistoryId);
        Assert.Contains(row.Findings, f => f.Code == "ambiguous_match");
    }

    [Fact]
    public void ARepeatedSourcePairAcrossDocumentsNeedsHumanSelectionForEachDocument()
    {
        var data = Data(Source(1), Source(2, document: "0043"));
        var rows = Prepared(data).Rows;
        Assert.All(rows, row => { Assert.Empty(row.Op); Assert.Contains(row.Findings, f => f.Code == "repeated_source_pair"); });
        data = Apply(data, new() { Action = "op", RowId = rows[0].Id, HistoryId = History(1).Id });
        Assert.Equal("TEST-OP-1", Prepared(data).Rows[0].Op); Assert.Empty(Prepared(data).Rows[1].Op);
    }

    [Fact]
    public void MixedSourceIdentitiesCannotUseOneMatchingPartToAssignTheWholeGroup()
    {
        var row = Assert.Single(RmfcEngine.Prepare([Source(1), Source(2) with { VinNombre = "Otro cliente" }], [History(1)]).Rows);
        Assert.Single(row.CandidateIds); Assert.Empty(row.Op);
        Assert.Contains(row.Findings, f => f.Code == "source_identity_incomplete");
    }

    [Fact]
    public void RefreshKeepsManualSelectionsQuantitiesBalancesSourcesOriginalsAndFrozenHistory()
    {
        var data = Data(Source(1, quantity: 4), Source(2, quantity: 7));
        data.History.Add(History(2, client: "Otro cliente"));
        var row = Prepared(data).Rows[0];
        data = Apply(data, new() { Action = "op", RowId = row.Id, HistoryId = History(2).Id });
        data = Apply(data, new() { Action = "quantity", RowId = row.Id, Quantity = 11 });
        data = Apply(data, new() { Action = "balance", RowId = row.Id, Balance = "001 saldo" });
        var next = Apply(data, new() { Action = "matchOps" });
        Assert.Equal(data.SourceRows, next.SourceRows); Assert.Equal(data.OriginalRows, next.OriginalRows);
        Assert.Equal(data.History, next.History); Assert.Equal(data.Decisions.Ops, next.Decisions.Ops);
        Assert.Equal(data.Decisions.Quantities, next.Decisions.Quantities); Assert.Equal(data.Decisions.Balances, next.Decisions.Balances);
        var updated = Assert.Single(next.Preparation!.Rows);
        Assert.Equal("TEST-OP-2", updated.Op); Assert.Equal(11m, updated.Quantity); Assert.Equal("001 saldo", updated.Balance);
        Assert.Equal(row.Partial, updated.Partial); Assert.Equal(3, data.Audit.Count);
        Assert.Equal("matchOps", next.Audit[^1].Action); Assert.Equal(Actor, next.Audit[^1].ActorId);
    }

    [Fact]
    public void AChangedIdentityDoesNotAutoReplaceAnUnreviewedHumanSelection()
    {
        var data = Data(Source(1));
        data.History.Add(History(2) with { Reference = "Nueva referencia" });
        data = Apply(data, new() { Action = "op", RowId = Prepared(data).Rows[0].Id, HistoryId = History(1).Id });
        data = Apply(data, new() { Action = "source", SourceRowId = data.SourceRows[0].Id,
            SourceValues = data.SourceRows[0] with { ProNombre = "Nueva referencia" } });
        Assert.Empty(Prepared(data).Rows[0].Op);
        var retained = Assert.Single(Prepared(data).RetainedDecisions);
        Assert.Equal("TEST-OP-1", retained.Value);
        data = Apply(data, new() { Action = "dismissRetained", RetainedId = retained.Id });
        Assert.Equal("TEST-OP-2", Prepared(data).Rows[0].Op);
    }

    [Fact]
    public void ExplicitHistoricalSelectionOnlyResolvesTheOpAndKeepsItsSnapshotRevision()
    {
        var data = Data(Source(1, quantity: 4), Source(2, quantity: 7));
        data.History[0] = data.History[0] with { Revision = 3 };
        var row = Prepared(data).Rows[0];
        var saved = Apply(data, new() { Action = "op", RowId = row.Id, HistoryId = data.History[0].Id });
        var after = Prepared(saved).Rows[0];
        Assert.Equal("TEST-OP-1", after.Op);
        Assert.DoesNotContain(after.Findings, f => f.Field == "op");
        Assert.Contains(after.Findings, f => f.Field == "quantity");
        Assert.Equal(3, Assert.Single(saved.History).Revision);
    }

    [Fact]
    public void UnknownHistoricalIdentityAndImplicitNaAreRejected()
    {
        var data = Data(Source(1));
        var row = Prepared(data).Rows[0];
        Assert.Throws<RmfcValidationException>(() => Apply(data,
            new() { Action = "op", RowId = row.Id, HistoryId = Guid.NewGuid() }));
        Assert.Throws<RmfcValidationException>(() => Apply(data, new() { Action = "op", RowId = row.Id }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("N/A")]
    [InlineData("  005 unidades  ")]
    public void BalanceIsAlwaysManualAndPreservesTheExactText(string text)
    {
        var data = Data(Source(1));
        var row = Prepared(data).Rows[0];
        Assert.Equal("", row.Balance);
        var saved = Apply(data, new() { Action = "balance", RowId = row.Id, Balance = text });
        var after = Prepared(saved).Rows[0];
        Assert.Equal(text, after.Balance);
        Assert.Equal(row.Findings.Length, after.Findings.Length);
        Assert.Equal(4m, after.Quantity);
    }

    [Fact]
    public void SourceCorrectionPreservesIdentityOriginalEvidenceAndOriginalRows()
    {
        var source = Source(1);
        var data = Data(source);
        var changes = source with { Id = Guid.NewGuid(), ExcelRow = 900, Sheet = "otra", McnProduct = "CORREGIDO",
            SourceCells = new() { ["MCNPRODUCT"] = "No debe sustituir la evidencia" } };
        var saved = Apply(data, new() { Action = "source", SourceRowId = source.Id, SourceValues = changes });
        var effective = Assert.Single(saved.SourceRows);
        Assert.Equal(source.Id, effective.Id); Assert.Equal(source.ExcelRow, effective.ExcelRow);
        Assert.Equal("Hoja1", effective.Sheet); Assert.Equal("CORREGIDO", effective.McnProduct);
        Assert.Equal("PX-001", effective.SourceCells["MCNPRODUCT"]);
        Assert.Equal("PX-001", Assert.Single(saved.OriginalRows).McnProduct);
        Assert.Equal("PX-001", Assert.Single(data.SourceRows).McnProduct);
    }

    [Fact]
    public void CorrectingAnAmountRecalculatesTheSumAndKeepsIndependentOpAndBalanceDecisions()
    {
        var data = Data(Source(1), Source(2));
        var row = Prepared(data).Rows[0];
        data = Apply(data, new() { Action = "op", RowId = row.Id, HistoryId = data.History[0].Id });
        data = Apply(data, new() { Action = "balance", RowId = row.Id, Balance = "0" });
        data = Apply(data, new() { Action = "source", SourceRowId = data.SourceRows[0].Id,
            SourceValues = data.SourceRows[0] with { McnParciO = 1.25m } });
        var after = Prepared(data).Rows[0];
        Assert.Equal(13.75m, after.Partial); Assert.Equal("0", after.Balance);
        Assert.Equal("TEST-OP-1", after.Op); Assert.Empty(Prepared(data).RetainedDecisions);
    }

    [Fact]
    public void ChangedIdentificationReopensTheOpWithoutLosingThePreviousDecision()
    {
        var data = Data(Source(1));
        var row = Prepared(data).Rows[0];
        data = Apply(data, new() { Action = "op", RowId = row.Id, HistoryId = data.History[0].Id });
        data = Apply(data, new() { Action = "source", SourceRowId = data.SourceRows[0].Id,
            SourceValues = data.SourceRows[0] with { ProNombre = "Producto corregido" } });
        var after = Assert.Single(Prepared(data).Rows);
        Assert.Equal(row.Id, after.Id); Assert.Equal("", after.Op);
        Assert.Contains(after.Findings, f => f.Field == "op");
        Assert.Contains(Prepared(data).RetainedDecisions, r => r.Field == "op" && r.Value == "TEST-OP-1");
    }

    [Fact]
    public void SplittingAGroupKeepsAllSourcesAndRetainsManualDecisionsWithoutDistributingThem()
    {
        var data = Data(Source(1, quantity: 4), Source(2, quantity: 7));
        var row = Prepared(data).Rows[0];
        data = Apply(data, new() { Action = "op", RowId = row.Id, HistoryId = data.History[0].Id });
        data = Apply(data, new() { Action = "quantity", RowId = row.Id, Quantity = 11 });
        data = Apply(data, new() { Action = "balance", RowId = row.Id, Balance = "123" });
        data = Apply(data, new() { Action = "source", SourceRowId = data.SourceRows[1].Id,
            SourceValues = data.SourceRows[1] with { McnNumeDoc = "0043" } });
        var after = Prepared(data);
        Assert.Equal(2, after.Rows.Length); Assert.Equal(2, after.SourceRows.Length);
        Assert.All(after.Rows, r => { Assert.Equal("", r.Op); Assert.Equal("", r.Balance); });
        Assert.Equal(3, after.RetainedDecisions.Length);
        Assert.Equal(25m, after.Rows.Sum(r => r.Partial));
        Assert.Equal(new[] { 4m, 7m }, after.Rows.Select(r => r.Quantity!.Value).Order().ToArray());
    }

    [Fact]
    public void MergingGroupsDoesNotChooseOneOfTheirBalancesByPosition()
    {
        var data = Data(Source(1), Source(2, document: "0043"));
        foreach (var row in Prepared(data).Rows)
            data = Apply(data, new() { Action = "balance", RowId = row.Id, Balance = row.DocumentNumber });
        data = Apply(data, new() { Action = "source", SourceRowId = data.SourceRows[1].Id,
            SourceValues = data.SourceRows[1] with { McnNumeDoc = "0042" } });
        var result = Prepared(data);
        Assert.Equal("", Assert.Single(result.Rows).Balance);
        Assert.Equal(2, result.RetainedDecisions.Count(d => d.Field == "balance"));
    }

    [Fact]
    public void RetainedManualValueIsPendingUntilExplicitReviewAndIsNeverDiscarded()
    {
        var data = Data(Source(1), Source(2));
        data = Apply(data, new() { Action = "balance", RowId = Prepared(data).Rows[0].Id, Balance = "12" });
        data = Apply(data, new() { Action = "source", SourceRowId = data.SourceRows[1].Id,
            SourceValues = data.SourceRows[1] with { McnNumeDoc = "0043" } });
        var before = Prepared(data);
        var retained = Assert.Single(before.RetainedDecisions);
        Assert.False(retained.Reviewed); Assert.Equal(2, retained.SourceRowIds.Length);
        Assert.Contains(before.Findings, f => f.RetainedId == retained.Id && f.Code == "retained_decision");
        data = Apply(data, new() { Action = "dismissRetained", RetainedId = retained.Id });
        var after = Prepared(data);
        Assert.Equal(before.TotalPending - 1, after.TotalPending);
        Assert.True(Assert.Single(after.RetainedDecisions).Reviewed);
        Assert.Equal("12", Assert.Single(after.RetainedDecisions).Value);
        Assert.All(after.Rows, row => Assert.Equal("", row.Balance));
        Assert.Contains(data.Audit, a => a.Action == "dismissRetained" && a.CommandJson.Contains(retained.Id));
    }

    [Fact]
    public void DismissedOldValueDoesNotReturnAutomaticallyIfTheCompositionIsRestored()
    {
        var data = Data(Source(1), Source(2));
        var initialRow = Prepared(data).Rows[0];
        data = Apply(data, new() { Action = "balance", RowId = initialRow.Id, Balance = "99" });
        data = Apply(data, new() { Action = "source", SourceRowId = data.SourceRows[1].Id,
            SourceValues = data.SourceRows[1] with { McnNumeDoc = "0043" } });
        var retained = Prepared(data).RetainedDecisions[0];
        data = Apply(data, new() { Action = "dismissRetained", RetainedId = retained.Id });
        data = Apply(data, new() { Action = "source", SourceRowId = data.SourceRows[1].Id,
            SourceValues = data.SourceRows[1] with { McnNumeDoc = "0042" } });
        Assert.Equal("", Assert.Single(Prepared(data).Rows).Balance);
        data = Apply(data, new() { Action = "balance", RowId = initialRow.Id, Balance = "99" });
        Assert.Equal("99", Assert.Single(Prepared(data).Rows).Balance);
    }

    [Fact]
    public void AQuantityCorrectionReopensItsHumanDecisionButKeepsTheOpAndBalance()
    {
        var data = Data(Source(1, quantity: 4), Source(2, quantity: 7));
        var row = Prepared(data).Rows[0];
        data = Apply(data, new() { Action = "op", RowId = row.Id, HistoryId = data.History[0].Id });
        data = Apply(data, new() { Action = "quantity", RowId = row.Id, Quantity = 11 });
        data = Apply(data, new() { Action = "balance", RowId = row.Id, Balance = "0" });
        data = Apply(data, new() { Action = "source", SourceRowId = data.SourceRows[0].Id,
            SourceValues = data.SourceRows[0] with { McnCantid = 5 } });
        var after = Prepared(data);
        Assert.Equal("TEST-OP-1", after.Rows[0].Op);
        Assert.Equal("0", after.Rows[0].Balance);
        Assert.Null(after.Rows[0].Quantity);
        Assert.Contains(after.Rows[0].Findings, f => f.Field == "quantity");
        Assert.Equal("quantity", Assert.Single(after.RetainedDecisions).Field);
    }

    [Fact]
    public void TooLargePartialRemainsAnExactFieldIncidenceInsteadOfCrashingPreparation()
    {
        var row = Assert.Single(RmfcEngine.Prepare([Source(1, partial: decimal.MaxValue), Source(2, partial: 1)], []).Rows);
        Assert.Null(row.Partial);
        Assert.Contains(row.Findings, f => f.Field == "partial" && f.Code == "out_of_range");
    }

    [Fact]
    public void MissingAndInvalidCommandsDoNotAcknowledgeAllOldValues()
    {
        var data = Data(Source(1));
        Assert.Throws<RmfcValidationException>(() => Apply(data,
            new() { Action = "dismissRetained", RetainedId = "nonexistent" }));
        Assert.Empty(data.Decisions.ReviewedRetainedIds);
    }

    [Fact]
    public void TextBeyondExcelCapacityIsRejectedBeforeChangingTheReport()
    {
        var data = Data(Source(1));
        Assert.Throws<RmfcValidationException>(() => Apply(data,
            new() { Action = "balance", RowId = Prepared(data).Rows[0].Id, Balance = new string('x', 32768) }));
        Assert.Throws<RmfcValidationException>(() => Apply(data,
            new() { Action = "source", SourceRowId = data.SourceRows[0].Id,
                SourceValues = data.SourceRows[0] with { ProNombre = new string('x', 32768) } }));
        Assert.Empty(data.Decisions.Balances); Assert.Empty(data.Audit);
    }

    [Fact]
    public void XmlForbiddenCharactersCannotProduceAnUnopenableExcel()
    {
        var data = Data(Source(1));
        Assert.Throws<RmfcValidationException>(() => Apply(data,
            new() { Action = "balance", RowId = Prepared(data).Rows[0].Id, Balance = "x\0y" }));
    }

    [Fact]
    public void InvalidSourceValuesStayVisibleAndDoNotBecomeInventedZeroes()
    {
        var source = Source(1) with { McnParciO = null, McnCantid = null, McnFecha = null,
            SourceCells = new() { ["MCNPARCI_O"] = "importe inválido" } };
        var row = Assert.Single(RmfcEngine.Prepare([source, Source(2)], []).Rows);
        Assert.Null(row.Partial); Assert.Null(row.Quantity);
        Assert.Contains(row.Findings, f => f.Field == "partial" && f.SourceRowIds.SequenceEqual(new[] { source.Id }));
        Assert.Contains(row.Findings, f => f.Field == "quantity");
        Assert.Contains(row.Findings, f => f.Field == "date");
    }

    [Fact]
    public void DuplicateOrEmptySourceIdentitiesAreRejected()
    {
        Assert.Throws<RmfcValidationException>(() => RmfcEngine.Prepare([Source(1), Source(1)], []));
        Assert.Throws<RmfcValidationException>(() => RmfcEngine.Prepare([Source(1) with { Id = Guid.Empty }], []));
    }

    [Fact]
    public void UnknownActionsOrStaleGroupIdsDoNotModifyTheInput()
    {
        var data = Data(Source(1));
        Assert.Throws<RmfcValidationException>(() => Apply(data,
            new() { Action = "automatic-op", RowId = Prepared(data).Rows[0].Id }));
        Assert.Throws<RmfcValidationException>(() => Apply(data,
            new() { Action = "balance", RowId = Guid.NewGuid(), Balance = "0" }));
        Assert.Empty(data.Audit); Assert.Empty(data.Decisions.Balances);
    }
}
