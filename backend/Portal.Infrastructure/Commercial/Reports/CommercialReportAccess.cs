using Microsoft.EntityFrameworkCore;
using Portal.Application.Commercial.Reports;
using Portal.Application.Identity;
using Portal.Domain.Commercial.Reports;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Commercial.Reports;

public static class CommercialReportAccess
{
    public static bool ReadAll(CurrentUserInfo user) => user.Permissions.Contains(ReportPermissionCodes.ViewAll);

    public static bool CanEdit(CurrentUserInfo user, Guid owner) => user.Permissions.Contains(ReportPermissionCodes.Edit)
        && (owner == user.Id || ReadAll(user) && user.Permissions.Contains(ReportPermissionCodes.EditAll));

    public static void RequireEdit(CurrentUserInfo user, Guid owner)
    {
        if (!CanEdit(user, owner)) throw new ReportValidationException("No tienes permiso para editar los datos compartidos de Comercial.", 403);
    }

    public static async Task<Guid> WorkspaceOwner(ApplicationDbContext db, CurrentUserInfo user, CancellationToken ct)
    {
        if (!ReadAll(user)) return user.Id;
        var owner = await db.Set<CommercialReportWorkspace>().AsNoTracking()
            .Where(w => w.Id == CommercialReportWorkspace.SharedId).Select(w => (Guid?)w.CustodianUserId).SingleOrDefaultAsync(ct);
        return owner ?? throw new ReportValidationException("El espacio común de reportes no está configurado. Solicita su provisión a Administración.", 409);
    }
}
