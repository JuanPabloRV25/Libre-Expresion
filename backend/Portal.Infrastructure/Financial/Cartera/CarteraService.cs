using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Portal.Application.Financial.Cartera;
using Portal.Domain.Auditing;
using Portal.Domain.Financial.Cartera;
using Portal.Infrastructure.Persistence;

namespace Portal.Infrastructure.Financial.Cartera;

public sealed class CarteraService(ApplicationDbContext db, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string RuleVersion = "manager-v1";

    public async Task<CarteraPreview> Preview(byte[] source, CancellationToken ct)
    {
        var (cutDate, rows) = CarteraExcel.Read(source);
        var advisors = await db.Set<CarteraAdvisor>().AsNoTracking()
            .Where(entry => entry.ManagerCode != null)
            .ToDictionaryAsync(entry => entry.ManagerCode!, ct);
        var projected = rows.Select(row =>
        {
            advisors.TryGetValue(Code(row.ManagerCode) ?? "", out var advisor);
            return row with { AdvisorId = advisor?.Id, Advisor = advisor?.Name, AdvisorPending = advisor?.IsActive != true };
        }).ToArray();
        return new(cutDate, Hash(JsonSerializer.SerializeToUtf8Bytes(new { RuleVersion, Source = Hash(source), projected }, Json)), projected);
    }

    public async Task<CarteraCutInfo> Confirm(byte[] source, string sourceName, string fingerprint,
        CarteraAdjustment[] adjustments, Guid actor, CancellationToken ct)
    {
        var preview = await Preview(source, ct);
        if (!StringComparer.Ordinal.Equals(preview.Fingerprint, fingerprint))
            throw new CarteraValidationException("El archivo o sus asignaciones cambiaron. Genera la vista previa de nuevo.", 409);
        if (adjustments.Length > preview.Rows.Length ||
            adjustments.Select(item => item.RowId).Distinct().Count() != adjustments.Length ||
            adjustments.Any(item => item.RowId < 1 || item.RowId > preview.Rows.Length ||
                string.IsNullOrWhiteSpace(item.Reason) || item.Reason.Length > 300))
            throw new CarteraValidationException("Revisa las correcciones y sus motivos.");
        var advisorIds = adjustments.Select(item => item.AdvisorId).Distinct().ToArray();
        var active = await db.Set<CarteraAdvisor>().AsNoTracking()
            .Where(entry => entry.IsActive && advisorIds.Contains(entry.Id)).ToDictionaryAsync(entry => entry.Id, ct);
        var rows = preview.Rows;
        foreach (var adjustment in adjustments)
        {
            if (!active.TryGetValue(adjustment.AdvisorId, out var advisor))
                throw new CarteraValidationException("Un asesor de la corrección ya no está disponible.", 409);
            var i = adjustment.RowId - 1;
            rows[i] = rows[i] with { AdvisorId = advisor.Id, Advisor = advisor.Name, AdvisorPending = false,
                AdjustmentReason = adjustment.Reason.Trim() };
        }

        var encodedRows = JsonSerializer.Serialize(rows, Json);
        var sourceHash = Hash(source);
        var resultHash = Hash(Encoding.UTF8.GetBytes(RuleVersion + "\n" + sourceHash + "\n" + encodedRows));
        var existing = await FindByHash(resultHash, ct);
        if (existing is not null) return existing;
        var cut = new CarteraCut
        {
            Id = Guid.NewGuid(), CutDate = preview.CutDate, CreatedAt = clock.GetUtcNow(), CreatedBy = actor,
            SourceName = sourceName, SourceHash = sourceHash, ResultHash = resultHash, Source = source, RowsJson = encodedRows,
        };
        db.Add(cut);
        db.Add(Audit("financial.cartera.confirmed", "CarteraCut", cut.Id, actor));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            var winner = await FindByHash(resultHash, ct);
            if (winner is not null) return winner;
            throw;
        }
        return new(cut.Id, cut.CutDate, cut.CreatedAt, cut.SourceName);
    }

    public Task<CarteraCutInfo[]> List(int offset, CancellationToken ct) => db.Set<CarteraCut>().AsNoTracking()
        .OrderByDescending(cut => cut.CutDate).ThenByDescending(cut => cut.CreatedAt).ThenByDescending(cut => cut.Id)
        .Skip(offset).Take(50).Select(cut => new CarteraCutInfo(cut.Id, cut.CutDate, cut.CreatedAt, cut.SourceName)).ToArrayAsync(ct);

    public async Task<CarteraCutReport?> Get(Guid id, CancellationToken ct)
    {
        var data = await db.Set<CarteraCut>().AsNoTracking().Where(cut => cut.Id == id)
            .Select(cut => new { Info = new CarteraCutInfo(cut.Id, cut.CutDate, cut.CreatedAt, cut.SourceName), cut.RowsJson })
            .SingleOrDefaultAsync(ct);
        return data is null ? null : new(data.Info, JsonSerializer.Deserialize<CarteraRow[]>(data.RowsJson, Json)
            ?? throw new InvalidOperationException("El corte guardado no contiene filas."));
    }

    public Task<CarteraAdvisor[]> Advisors(bool showDisabled, CancellationToken ct) => db.Set<CarteraAdvisor>()
        .AsNoTracking().Where(entry => showDisabled || entry.IsActive).OrderBy(entry => entry.Name).ToArrayAsync(ct);

    public async Task<CarteraAdvisor?> UpdateAdvisor(Guid? id, CarteraAdvisorUpdate change, Guid actor, CancellationToken ct)
    {
        var name = change.Name?.Trim() ?? "";
        var code = Code(change.ManagerCode);
        var nameKey = NameKey(name);
        if (name.Length is 0 or > 160 || nameKey.Length is 0 or > 320 ||
            name.Any(char.IsControl) || code is { Length: > 32 } || code?.Any(char.IsControl) == true)
            throw new CarteraValidationException("Revisa el nombre y el código de Manager.");
        var table = db.Set<CarteraAdvisor>();
        var record = id is null ? new CarteraAdvisor { Id = Guid.NewGuid() } : await table.FindAsync([id.Value], ct);
        if (record is null) return null;
        if (id is not null && record.Version != change.Version)
            throw new CarteraValidationException("El asesor cambió. Vuelve a abrir el panel.", 409);
        if (await table.AnyAsync(entry => entry.Id != record.Id &&
            (entry.NameKey == nameKey || (code != null && entry.ManagerCode == code)), ct))
            throw new CarteraValidationException("El nombre o el código de Manager ya está asignado.", 409);
        if (id is not null && record.Name == name && record.ManagerCode == code && record.IsActive == change.IsActive)
            return record;

        record.Name = name;
        record.NameKey = nameKey;
        record.ManagerCode = code;
        record.IsActive = change.IsActive;
        record.Version = Guid.NewGuid();
        if (id is null) table.Add(record);
        db.Add(Audit("financial.cartera.advisor_updated", "CarteraAdvisor", record.Id, actor,
            JsonSerializer.Serialize(new { record.Name, record.IsActive })));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException ||
            ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        { throw new CarteraValidationException("El catálogo cambió. Vuelve a abrir el panel.", 409); }
        return record;
    }

    private Task<CarteraCutInfo?> FindByHash(string hash, CancellationToken ct) => db.Set<CarteraCut>().AsNoTracking()
        .Where(cut => cut.ResultHash == hash).Select(cut => new CarteraCutInfo(cut.Id, cut.CutDate, cut.CreatedAt, cut.SourceName))
        .SingleOrDefaultAsync(ct);

    private AuditEvent Audit(string action, string entityType, Guid id, Guid actor, string? metadata = null) => new()
    {
        Id = Guid.NewGuid(), Action = action, EntityType = entityType, EntityId = id.ToString(),
        ActorUserId = actor, OccurredAt = clock.GetUtcNow(), Result = "success", Metadata = metadata
    };

    private static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));
    private static string? Code(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim().ToUpperInvariant();
    private static string NameKey(string name) => string.Join(' ', name.Normalize(NormalizationForm.FormD)
        .Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
        .Aggregate(new StringBuilder(), (value, ch) => value.Append(ch)).ToString().ToUpperInvariant()
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
