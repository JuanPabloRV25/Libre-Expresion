namespace Portal.Domain.Commercial.Reports;

// One shared reporting workspace. Custody is retained for existing sources and
// period settings; authorization is always determined by permissions.
public sealed class CommercialReportWorkspace
{
    public const int SharedId = 1;
    public int Id { get; set; } = SharedId;
    public Guid CustodianUserId { get; set; }
}
