namespace Portal.Application.Commercial.Reports;

public static class ReportRowTrashPolicy
{
    public static SalesGroup[] Rows(SalesReportData data) => data.Preparation?.Rows.ToArray() ?? SalesReportEngine.Groups(data);

    public static void Change(SalesReportData data, string[] keys, bool restore, Guid actor, string reason, DateTimeOffset when)
    {
        var rows = Rows(data);
        data.TrashedRows ??= [];
        if (restore)
        {
            var entries = data.TrashedRows.Where(t => keys.Contains(t.Row.Key)).OrderBy(t => t.Position).ToArray();
            foreach (var entry in entries)
            {
                if (data.Preparation is { } prepared)
                {
                    if (prepared.Rows.Any(r => r.Key == entry.Row.Key || r.DetailIds.Intersect(entry.Row.DetailIds).Any()))
                        throw new ReportValidationException("Las partidas de la fila ya pertenecen a otro registro. Recarga el informe.", 409);
                    var following = entry.FollowingKeys.FirstOrDefault(key => prepared.Rows.Any(r => r.Key == key));
                    var index = following is null ? Math.Min(entry.Position, prepared.Rows.Count) : prepared.Rows.FindIndex(r => r.Key == following);
                    prepared.Rows.Insert(index, entry.Row);
                    if (prepared.Review is { } review) review.Cases.AddRange(entry.Cases);
                }
                data.TrashedRows.Remove(entry);
            }
        }
        else
        {
            foreach (var row in rows.Where(r => keys.Contains(r.Key)))
            {
                var position = Array.FindIndex(rows, r => r.Key == row.Key);
                var entry = new TrashedReportRow { Row = row, Position = position,
                    FollowingKeys = rows.Skip(position + 1).Select(r => r.Key).Take(100).ToArray(),
                    DeletedAt = when, DeletedByUserId = actor, Reason = reason };
                if (data.Preparation is { } prepared)
                {
                    prepared.Rows.RemoveAll(r => r.Key == row.Key);
                    if (prepared.Review is { } review)
                    {
                        entry.Cases = review.Cases.Where(c => c.RowKey == row.Key).ToList();
                        review.Cases.RemoveAll(c => c.RowKey == row.Key);
                    }
                }
                data.TrashedRows.Add(entry);
            }
        }
        if (data.Preparation?.Review is { } approvals)
        {
            data.Preparation.EmptyByDeletion = data.Preparation.Rows.Count == 0 && data.TrashedRows.Count > 0;
            foreach (var approval in approvals.Approvals) approval.Valid = false;
            approvals.Summary = ReportReviewPolicy.Summary(data);
        }
        if (data.TrashedRows.Count == 0) data.TrashedRows = null;
    }
}
