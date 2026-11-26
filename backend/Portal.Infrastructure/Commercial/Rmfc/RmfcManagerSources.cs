using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Rmfc;

namespace Portal.Infrastructure.Commercial.Rmfc;

public sealed partial class RmfcReportService
{
    private async Task<RmfcManagerPlan> ManagerPlan(Guid owner, RmfcReportData data, CancellationToken ct)
    {
        var sources = await db.CommercialReportSources.AsNoTracking()
            .Where(s => s.OwnerUserId == owner && s.Kind == "manager").OrderBy(s => s.Id).ToArrayAsync(ct);
        var evidence = new List<RmfcManagerLink>();
        foreach (var source in sources)
        {
            if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(source.OriginalBytes)), source.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new RmfcValidationException("Una fuente de ventas no coincide con su huella. No se conciliaron sus documentos.", 409);
            evidence.AddRange(RmfcExcel.ReadManagerLinks(source.OriginalBytes, source.Id, source.FileName, source.Sha256));
        }
        return RmfcManagerReconciler.Build(data, evidence);
    }
}
