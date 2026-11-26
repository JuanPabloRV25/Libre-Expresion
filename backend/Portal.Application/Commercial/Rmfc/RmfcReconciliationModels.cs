namespace Portal.Application.Commercial.Rmfc;

public sealed record RmfcReferenceRow(int ExcelRow, DateOnly? Date, string Client, string Product,
    string Op, string DocumentType, string DocumentNumber, decimal? Quantity, decimal? Partial, string Balance)
{
    public string Sheet { get; init; } = "";
    public string ProductCode { get; init; } = "";
    public int[] PartRows { get; init; } = [];
}
public sealed record RmfcSheetCoverage(string Name, bool Hidden, int Rows, string Disposition);
public sealed record RmfcReferenceWorkbook(string FileName, string Sha256, string Sheet,
    RmfcReferenceRow[] Rows, RmfcSheetCoverage[] Sheets, string[] Warnings);
public sealed record RmfcReferenceSource(Guid Id, string FileName, string Sha256, string Sheet,
    DateTimeOffset AppliedAt, int LinkedRecords);
public sealed record RmfcReconciledDocumentSource(Guid SourceId, string Sha256, string Sheet,
    int MainExcelRow, int[] InvoiceExcelRows, int[] InputInvoiceRows, string Mode,
    string RowFingerprint, string ReferenceOp, decimal Quantity)
{
    public DateOnly? InvoiceDate { get; init; }
    public RmfcReferenceWitness[] MainWitnesses { get; init; } = [];
    public RmfcReferenceWitness[] InvoiceWitnesses { get; init; } = [];
}
public sealed record RmfcReferenceWitness(string Sheet, int ExcelRow);
public sealed record RmfcReconciliationLink(Guid RowId, string DocumentType, string DocumentNumber,
    string Client, string Product, string RelatedType, string RelatedNumber, RmfcReconciledDocumentSource Evidence);
public sealed record RmfcReconciliationIssue(Guid RowId, string DocumentNumber, string Reason);
public sealed record RmfcReconciliationPlan(int Version, string FileName, string Sha256, string Sheet,
    string Token, int TotalRows, int Preserved, RmfcReconciliationLink[] Links,
    RmfcReconciliationIssue[] Unresolved, string[] Warnings)
{
    public int Matched => Links.Length;
    public RmfcOpReconciliationPlan? Ops { get; init; }
    public int ChangedRows => Links.Select(l => l.RowId).Concat(Ops?.Links.Select(l => l.RowId) ?? []).Distinct().Count();
}
