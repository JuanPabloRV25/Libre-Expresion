using Microsoft.EntityFrameworkCore;
using Npgsql;
using Portal.Application.Financial.Commissions;
using Portal.Application.Identity;
using Portal.Domain.Financial.Commissions;
using Portal.Infrastructure.Identity;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Financial.Commissions;

public sealed class CommissionDeliveryService(ApplicationDbContext db, CommissionService commissions, TimeProvider time)
{
    public static bool CanReceive(CurrentUserInfo session) => session.IsActive && !session.MustChangePassword &&
        session.AvailableRoles.Any(role => session.ActiveRoleIds.Contains(role.Id)
            && role.Name is "Agente Comercial" or "Asesor Comercial");

    public async Task<CommissionRecipient[]> Recipients(DateOnly month, CancellationToken ct)
    {
        var report = await Approved(month, ct);
        var users = await (from user in db.Users.AsNoTracking()
                           join membership in db.Set<ApplicationUserRole>().AsNoTracking() on user.Id equals membership.UserId
                           join role in db.Roles.AsNoTracking() on membership.RoleId equals role.Id
                           where user.IsActive && role.IsActive && (role.NormalizedName == "AGENTE COMERCIAL" ||
                               role.NormalizedName == "ASESOR COMERCIAL")
                           select new { user.Id, user.FirstName, user.LastName }).Distinct().ToArrayAsync(ct);
        var delivered = await db.Set<CommissionDelivery>().AsNoTracking().Where(item => item.Month == month)
            .Select(item => item.RecipientId).ToArrayAsync(ct);
        var priorRecipients = delivered.ToHashSet();
        var names = report.Calculation!.Totals.Where(total => !string.IsNullOrWhiteSpace(total.Advisor))
            .GroupBy(total => CommissionText.Key(total.Advisor)).Where(group => group.Count() == 1)
            .Select(group =>
            {
                var name = group.Single().Advisor;
                var rule = report.Settings.Advisors.SingleOrDefault(item => CommissionText.Key(item.Name) == group.Key);
                return (Name: name, Names: (rule?.Aliases ?? []).Append(name).Select(Identity).ToHashSet());
            }).ToArray();

        var options = new List<CommissionRecipient>();
        foreach (var user in users)
        {
            var fullName = (user.FirstName + " " + user.LastName).Trim();
            var identity = Identity(fullName);
            var matches = names.Where(candidate => identity.Length > 0 && candidate.Names.Contains(identity)).Take(2).ToArray();
            if (matches.Length == 1)
                options.Add(new(user.Id, fullName, matches[0].Name, priorRecipients.Contains(user.Id)));
        }
        return options.GroupBy(option => CommissionText.Key(option.Advisor)).Where(group => group.Count() == 1)
            .Select(group => group.Single()).OrderBy(option => option.Name).ToArray();
    }

    public async Task<CommissionRecipient[]> Send(DateOnly month, CommissionDeliveryRequest request, Guid actor, CancellationToken ct)
    {
        if (request.Recipients is not { Length: > 0 and <= 200 })
            throw new CommissionException("Selecciona los asesores a quienes quieres enviar el resultado.");
        var report = await Approved(month, ct);
        if (report.Version != request.Version)
            throw new CommissionException("El período cambió. Vuelve a abrir la liquidación.", 409);
        var ids = request.Recipients.ToHashSet();
        var options = (await Recipients(month, ct)).Where(option => ids.Contains(option.UserId)).ToArray();
        if (options.Length != ids.Count)
            throw new CommissionException("Uno de los asesores ya no está disponible para este período.", 409);
        await Persist(month, options, actor, ct);
        return options.Select(option => option with { Delivered = true }).ToArray();
    }

    public Task<CommissionDeliveryNotice[]> Inbox(Guid userId, CancellationToken ct) =>
        (from delivery in db.Set<CommissionDelivery>().AsNoTracking()
         join period in db.Set<CommissionPeriod>().AsNoTracking() on delivery.Month equals period.Month
         where delivery.RecipientId == userId && period.Status == "Aprobada"
         orderby delivery.SentAt descending
         select new CommissionDeliveryNotice(delivery.Id, delivery.Month, delivery.SentAt, delivery.ReadAt != null))
        .ToArrayAsync(ct);

    public async Task<CommissionPersonalResult?> Detail(Guid id, Guid userId, CancellationToken ct)
    {
        var delivery = await Find(id, userId, ct);
        if (delivery is null) return null;
        var view = await commissions.Get(delivery.Month, ct);
        if (view.Status != "Aprobada" || view.Calculation is not { } report) return null;
        var key = CommissionText.Key(delivery.Advisor);
        var total = report.Totals.SingleOrDefault(row => CommissionText.Key(row.Advisor) == key);
        if (total is null) return null;
        var rule = view.Settings.Advisors.SingleOrDefault(item => CommissionText.Key(item.Name) == key);
        var invoices = report.Lines.Where(row => CommissionText.Key(row.Advisor) == key)
            .Select(row => new CommissionPersonalInvoice(row.Invoice, row.Customer, row.Line, row.PaidOn,
                row.Collected, row.Rate, row.Commission + (rule?.Chief == true ? row.ChiefCommission : 0), row.State)).ToArray();
        return new(view.Month, new(total.Advisor, total.Sales, total.CommercialSales, total.Target, total.Attainment,
                total.Collections, invoices.Sum(invoice => invoice.Commission)), rule?.Bands ?? [], invoices,
            report.Sales.Where(row => CommissionText.Key(row.Advisor) == key)
                .Select(row => new CommissionPersonalSale(row.Sale.Number, row.Sale.Day, row.Sale.Customer, row.Line,
                    row.Sale.Credits - row.Sale.Debits, row.State)).ToArray());
    }

    public async Task<bool> MarkRead(Guid id, Guid userId, CancellationToken ct)
    {
        var delivery = await Find(id, userId, ct);
        if (delivery is null) return false;
        if (delivery.ReadAt is null)
        {
            delivery.ReadAt = time.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }
        return true;
    }

    private Task<CommissionDelivery?> Find(Guid id, Guid userId, CancellationToken ct) =>
        db.Set<CommissionDelivery>().SingleOrDefaultAsync(item => item.Id == id && item.RecipientId == userId, ct);

    private async Task<CommissionView> Approved(DateOnly month, CancellationToken ct)
    {
        var report = await commissions.Get(month, ct);
        return report is { Status: "Aprobada", Calculation: not null } ? report :
            throw new CommissionException("Aprueba la liquidación antes de enviar resultados.", 409);
    }

    private async Task Persist(DateOnly month, CommissionRecipient[] recipients, Guid actor, CancellationToken ct)
    {
        var deliveries = db.Set<CommissionDelivery>();
        var ids = recipients.Select(recipient => recipient.UserId).ToArray();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var sent = (await deliveries.AsNoTracking().Where(item => item.Month == month && ids.Contains(item.RecipientId))
                .Select(item => item.RecipientId).ToArrayAsync(ct)).ToHashSet();
            var now = time.GetUtcNow();
            var pending = recipients.Where(recipient => !sent.Contains(recipient.UserId)).Select(recipient => new CommissionDelivery
            {
                Id = Guid.NewGuid(), Month = month, RecipientId = recipient.UserId, SenderId = actor,
                Advisor = recipient.Advisor, SentAt = now,
            }).ToArray();
            if (pending.Length == 0) return;
            deliveries.AddRange(pending);
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException ex) when (attempt == 0 &&
                ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                foreach (var delivery in pending) db.Entry(delivery).State = EntityState.Detached;
            }
        }
    }

    private static string Identity(string? value) =>
        string.Join(' ', CommissionText.Key(value).Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
}
