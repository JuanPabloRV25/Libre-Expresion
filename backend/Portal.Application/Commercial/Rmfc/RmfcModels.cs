namespace Portal.Application.Commercial.Rmfc;

public sealed record RmfcSourceRow
{
    // A finalized external row is already a business result. Do not regroup its
    // quantity or amount as though it were an unprepared Manager line.
    public bool ImportedFinalRow { get; init; }
    public string? SourceProfile { get; init; }
    public Guid Id { get; init; }
    public int ExcelRow { get; init; }
    public string Sheet { get; init; } = "Hoja1";
    public Dictionary<string, string> SourceCells { get; init; } = [];
    public string? McnVincula { get; init; }
    public string? VinNombre { get; init; }
    public string? McnProduct { get; init; }
    public string? ProNombre { get; init; }
    public DateOnly? McnFecha { get; init; }
    public string? McnTipoDoc { get; init; }
    public string? McnNumeDoc { get; init; }
    public decimal? McnCantid { get; init; }
    public decimal? McnParciO { get; init; }
}

public sealed record RmfcHistoryEntry
{
    public Guid Id { get; init; }
    public int Revision { get; init; } = 1;
    public string Op { get; init; } = "";
    public string Client { get; init; } = "";
    public string Nit { get; init; } = "";
    public string Reference { get; init; } = "";
    public string ProductCode { get; init; } = "";
    public string Product { get; init; } = "";
}

public sealed record RmfcOpDecision(Guid RowId, string DependencyFingerprint, Guid HistoryId)
{
    public Guid[] SourceRowIds { get; init; } = [];
}
public sealed record RmfcQuantityDecision(Guid RowId, string DependencyFingerprint, decimal Quantity)
{
    public Guid[] SourceRowIds { get; init; } = [];
}
public sealed record RmfcBalanceDecision(Guid RowId, string DependencyFingerprint, string Balance)
{
    public Guid[] SourceRowIds { get; init; } = [];
}
public sealed class RmfcDecisions
{
    public List<RmfcVerifiedOp> VerifiedOps { get; set; } = [];
    public List<RmfcOpReview> OpReviews { get; set; } = [];
    public List<RmfcRowEdit> Rows { get; set; } = [];
    public List<RmfcDocumentEdit> Documents { get; set; } = [];
    public List<RmfcOpDecision> Ops { get; set; } = [];
    public List<RmfcQuantityDecision> Quantities { get; set; } = [];
    public List<RmfcBalanceDecision> Balances { get; set; } = [];
    public List<string> ReviewedRetainedIds { get; set; } = [];
}

public sealed record RmfcFinding(string Id, Guid RowId, string Field, string Code, string Message,
    Guid[] SourceRowIds)
{
    public string? RetainedId { get; init; }
}
public sealed record RmfcRetainedDecision(Guid RowId, string Field, string Value,
    string DependencyFingerprint, string Reason)
{
    public string Id { get; init; } = "";
    public Guid[] SourceRowIds { get; init; } = [];
    public bool Reviewed { get; init; }
}

public sealed record RmfcRow
{
    public Guid Id { get; init; }
    public Guid[] SourceRowIds { get; init; } = [];
    public DateOnly? Date { get; init; }
    public string Client { get; init; } = "";
    public string ProductCode { get; init; } = "";
    public string Product { get; init; } = "";
    public string Op { get; init; } = "";
    public Guid? SelectedHistoryId { get; init; }
    public string DocumentType { get; init; } = "";
    public string DocumentNumber { get; init; } = "";
    public decimal? Quantity { get; init; }
    public decimal? Partial { get; init; }
    public string Balance { get; init; } = "";
    public RmfcDocument[] Documents { get; init; } = [];
    public Guid[] CandidateIds { get; init; } = [];
    public RmfcFinding[] Findings { get; init; } = [];
    public string OpFingerprint { get; init; } = "";
    public string QuantityFingerprint { get; init; } = "";
    public string BalanceFingerprint { get; init; } = "";
}

public sealed record RmfcPreparation(RmfcSourceRow[] SourceRows, RmfcRow[] Rows,
    RmfcFinding[] Findings, RmfcRetainedDecision[] RetainedDecisions)
{
    public int TotalPending => Findings.Length;
    public int TotalOpPending => Findings.Count(f => f.Field == "op");
}

public sealed record RmfcAuditEntry(Guid ActorId, DateTimeOffset At, int Version,
    string Action, Guid? RowId, Guid? SourceRowId, string Summary)
{
    public string CommandJson { get; init; } = "";
}
public sealed class RmfcReportData
{
    public List<RmfcSourceRow> OriginalRows { get; set; } = [];
    public List<RmfcSourceRow> SourceRows { get; set; } = [];
    public List<RmfcHistoryEntry> History { get; set; } = [];
    public RmfcDecisions Decisions { get; set; } = new();
    public List<RmfcAuditEntry> Audit { get; set; } = [];
    public List<RmfcReferenceSource> ReferenceSources { get; set; } = [];
    public RmfcPreparation? Preparation { get; set; }
}

public sealed record RmfcReportSummary(Guid Id, string Name, int Version,
    DateTimeOffset UpdatedAt, int TotalRows, int TotalPending);
public sealed record RmfcReportDto(Guid Id, string Name, int Version, DateTimeOffset UpdatedAt,
    string SourceFile, RmfcSourceRow[] SourceRows, RmfcHistoryEntry[] History,
    RmfcRow[] Rows, RmfcFinding[] Findings, RmfcRetainedDecision[] RetainedDecisions)
{
    public int TotalPending => Findings.Count(f => f.Field == "op");
    public RmfcDocument[] UnlinkedDocuments { get; init; } = [];
    public bool CanEdit { get; init; }
    public bool CanRefreshOpMatches { get; init; }
    public Guid? HistorySnapshotId { get; init; }
    public RmfcReferenceSource[] ReferenceSources { get; init; } = [];
}

// Exactly one action is applied per explicit save. Version is validated by the
// persistence service before replacing the report JSON.
public sealed record SaveRmfcReportRequest
{
    public RmfcDocumentEdit? RelatedDocument { get; init; }
    public RmfcRow? RowValues { get; init; }
    public string[]? RowFields { get; init; }
    public int Version { get; init; }
    public string Action { get; init; } = ""; // source | op | quantity | balance | dismissRetained | matchOps
    public Guid? RowId { get; init; }
    public Guid? SourceRowId { get; init; }
    public RmfcSourceRow? SourceValues { get; init; }
    public string[]? SourceFields { get; init; }
    public Guid? HistoryId { get; init; }
    public decimal? Quantity { get; init; }
    public string? Balance { get; init; }
    public string? RetainedId { get; init; }
}

public sealed record RmfcRowEdit(Guid RowId, Guid[] SourceRowIds, string[] Fields, RmfcRow Values);

public sealed record RmfcDocument(Guid? RowId, string DocumentType, string DocumentNumber)
{
    public string? Reason { get; init; }
}
public sealed record RmfcDocumentEdit(Guid RowId, Guid? LinkedRowId, string DocumentType, string DocumentNumber)
{
    public RmfcReconciledDocumentSource? ReconciledSource { get; init; }
}
public sealed record RmfcDocumentLayout(RmfcRow[] Rows, RmfcDocument[] UnlinkedDocuments, RmfcFinding[] Findings);
