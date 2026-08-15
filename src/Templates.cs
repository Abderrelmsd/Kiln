using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Bedrock;
using Kiln.Data;
using Silo;

namespace Kiln;

public sealed record TemplateInfo(string Key, OutputFormat Format, int Version, string? Description, long SizeBytes, string? CreatedBy, DateTimeOffset CreatedAt, bool BuiltIn = false);

public sealed class TemplateUpload
{
    public required string Key { get; init; }
    public required OutputFormat Format { get; init; }
    /// <summary>HTML: Scriban text. PDF/PNG: a document definition (JSON). XLSX: a workbook definition (JSON). CSV: a CSV definition (JSON).</summary>
    public required string Content { get; init; }
    public string? Description { get; init; }
    public string? CreatedBy { get; init; }
}

/// <summary>A tenant's custom templates: bodies in Silo, references in Bedrock. Every save is a new immutable version. Acts on the ambient tenant.</summary>
public interface IKilnTemplates
{
    /// <summary>Validates the template (it must parse and pass structural checks), stores it and returns the new version.</summary>
    /// <exception cref="TemplateException"/>
    Task<TemplateInfo> PutAsync(TemplateUpload upload, CancellationToken cancellationToken = default);
    Task<TemplateInfo?> GetAsync(string key, OutputFormat format, int? version = null, CancellationToken cancellationToken = default);
    Task<string?> ReadContentAsync(string key, OutputFormat format, int? version = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TemplateInfo>> ListAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TemplateInfo>> ListVersionsAsync(string key, OutputFormat format, CancellationToken cancellationToken = default);
    /// <summary>Removes every version of the template and its stored bodies.</summary>
    Task<bool> DeleteAsync(string key, OutputFormat format, CancellationToken cancellationToken = default);
}

/// <summary>A template shipped with the application: available to every tenant unless the tenant defines one with the same key and format.</summary>
public sealed record BuiltInTemplate(string Key, OutputFormat Format, string Content, string? Description = null);

public interface IKilnTemplateIndex
{
    Task AddAsync(TemplateRow row, CancellationToken ct);
    Task<TemplateRow?> GetAsync(string key, OutputFormat format, int? version, CancellationToken ct);
    Task<IReadOnlyList<TemplateRow>> ListAsync(CancellationToken ct);
    Task<IReadOnlyList<TemplateRow>> ListVersionsAsync(string key, OutputFormat format, CancellationToken ct);
    Task<IReadOnlyList<TemplateRow>> DeleteAsync(string key, OutputFormat format, CancellationToken ct);
}

public sealed class InMemoryKilnTemplateIndex(ITenantContext tenant) : IKilnTemplateIndex
{
    private readonly Lock _gate = new();
    private readonly List<TemplateRow> _rows = [];
    private bool Mine(TemplateRow r) => r.TenantId == tenant.TenantId;

    public Task AddAsync(TemplateRow row, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_rows.Any(r => Mine(r) && r.Key == row.Key && r.Format == row.Format && r.Version == row.Version)) throw new KilnException("That template version already exists.");
            _rows.Add(row);
        }
        return Task.CompletedTask;
    }

    public Task<TemplateRow?> GetAsync(string key, OutputFormat format, int? version, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(_rows.Where(r => Mine(r) && r.Key == key && r.Format == format && (version is null || r.Version == version)).OrderByDescending(r => r.Version).FirstOrDefault());
    }

    public Task<IReadOnlyList<TemplateRow>> ListAsync(CancellationToken ct)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<TemplateRow>>(_rows.Where(Mine).GroupBy(r => (r.Key, r.Format)).Select(g => g.OrderByDescending(r => r.Version).First()).OrderBy(r => r.Key, StringComparer.Ordinal).ThenBy(r => r.Format).ToList());
    }

    public Task<IReadOnlyList<TemplateRow>> ListVersionsAsync(string key, OutputFormat format, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<TemplateRow>>(_rows.Where(r => Mine(r) && r.Key == key && r.Format == format).OrderBy(r => r.Version).ToList());
    }

    public Task<IReadOnlyList<TemplateRow>> DeleteAsync(string key, OutputFormat format, CancellationToken ct)
    {
        lock (_gate)
        {
            var gone = _rows.Where(r => Mine(r) && r.Key == key && r.Format == format).ToList();
            foreach (var r in gone) _rows.Remove(r);
            return Task.FromResult<IReadOnlyList<TemplateRow>>(gone);
        }
    }
}

public sealed class EfKilnTemplateIndex(IKilnDbFactory dbs) : IKilnTemplateIndex
{
    public async Task AddAsync(TemplateRow row, CancellationToken ct)
    {
        await using var db = dbs.CreateTenant();
        db.Templates.Add(row);
        await db.SaveChangesAsync(ct);
    }

    public async Task<TemplateRow?> GetAsync(string key, OutputFormat format, int? version, CancellationToken ct)
    {
        await using var db = dbs.CreateTenant();
        var q = db.Templates.AsNoTracking().Where(r => r.Key == key && r.Format == format);
        if (version is { } v) q = q.Where(r => r.Version == v);
        return await q.OrderByDescending(r => r.Version).FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<TemplateRow>> ListAsync(CancellationToken ct)
    {
        await using var db = dbs.CreateTenant();
        var all = await db.Templates.AsNoTracking().ToListAsync(ct);
        return all.GroupBy(r => (r.Key, r.Format)).Select(g => g.OrderByDescending(r => r.Version).First()).OrderBy(r => r.Key, StringComparer.Ordinal).ThenBy(r => r.Format).ToList();
    }

    public async Task<IReadOnlyList<TemplateRow>> ListVersionsAsync(string key, OutputFormat format, CancellationToken ct)
    {
        await using var db = dbs.CreateTenant();
        return await db.Templates.AsNoTracking().Where(r => r.Key == key && r.Format == format).OrderBy(r => r.Version).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<TemplateRow>> DeleteAsync(string key, OutputFormat format, CancellationToken ct)
    {
        await using var db = dbs.CreateTenant();
        var rows = await db.Templates.Where(r => r.Key == key && r.Format == format).ToListAsync(ct);
        db.Templates.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        return rows;
    }
}

internal static class TemplateValidator
{
    public static void Validate(OutputFormat format, string content, ITemplateEngine engine, KilnOptions o)
    {
        if (string.IsNullOrWhiteSpace(content)) throw new TemplateException("The template is empty.");
        if (content.Length > o.MaxTemplateBytes) throw new TemplateException($"The template is larger than {o.MaxTemplateBytes} characters.");
        switch (format)
        {
            case OutputFormat.Html: engine.Validate(content); break;
            case OutputFormat.Pdf or OutputFormat.Png:
            {
                var d = KilnJson.Parse<DocumentDefinition>(content, "document");
                if (d.Blocks.Count == 0) throw new TemplateException("A document needs at least one block.");
                if (d.Blocks.Count > o.MaxBlocks) throw new TemplateException($"More than {o.MaxBlocks} blocks.");
                var known = new[] { "heading", "paragraph", "list", "table", "keyvalue", "image", "spacer", "line", "pagebreak" };
                foreach (var b in d.Blocks)
                {
                    if (!known.Contains(b.Type)) throw new TemplateException($"Unknown block type '{b.Type}'.");
                    if (b.Type == "table" && b.Columns is not { Count: > 0 }) throw new TemplateException("A table block needs columns.");
                    foreach (var text in new[] { b.Text, b.If, b.Src }.Concat(b.Items ?? []).Concat((b.Pairs ?? []).SelectMany(p => new[] { p.Label, p.Value })).Where(t => t is not null)) engine.Validate(text!);
                }
                if (d.Header is not null) engine.Validate(d.Header);
                if (d.Footer is not null) engine.Validate(d.Footer);
                break;
            }
            case OutputFormat.Xlsx:
            {
                var w = KilnJson.Parse<WorkbookDefinition>(content, "workbook");
                if (w.Sheets.Count is 0 or > 50) throw new TemplateException("A workbook needs 1-50 sheets.");
                foreach (var s in w.Sheets) if (s.Columns.Count is 0 or > 200) throw new TemplateException($"Sheet '{s.Name}' needs 1-200 columns.");
                break;
            }
            case OutputFormat.Csv:
                if (KilnJson.Parse<CsvDefinition>(content, "CSV").Columns.Count == 0) throw new TemplateException("A CSV template needs at least one column.");
                break;
        }
    }
}

internal sealed class KilnTemplates(IKilnTemplateIndex index, ISilo silo, ITemplateEngine engine, ITenantContext tenant, IEnumerable<BuiltInTemplate> builtIns, IOptions<KilnOptions> options, TimeProvider time) : IKilnTemplates
{
    private readonly KilnOptions _o = options.Value;

    public async Task<TemplateInfo> PutAsync(TemplateUpload u, CancellationToken ct = default)
    {
        var tenantId = tenant.RequireTenantId();
        if (string.IsNullOrWhiteSpace(u.Key) || u.Key.Length > 100 || !u.Key.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.')) throw new TemplateException("A template key is 1-100 letters, digits, '-', '_' or '.'.");
        TemplateValidator.Validate(u.Format, u.Content, engine, _o);

        var previous = await index.GetAsync(u.Key, u.Format, null, ct);
        var bytes = System.Text.Encoding.UTF8.GetBytes(u.Content);
        await using var body = new MemoryStream(bytes);
        var stored = await silo.UploadAsync(new UploadRequest
        {
            FileName = $"{u.Key}.v{(previous?.Version ?? 0) + 1}.{(u.Format == OutputFormat.Html ? "html" : "json")}",
            ContentType = u.Format == OutputFormat.Html ? "text/html" : "application/json", CreatedBy = u.CreatedBy, OwnerTags = [new OwnerRef("kiln-template", u.Key)],
        }, body, ct);

        var row = new TemplateRow
        {
            Id = Guid.NewGuid(), TenantId = tenantId, Key = u.Key, Format = u.Format, Version = (previous?.Version ?? 0) + 1, SiloObjectId = stored.Id,
            Description = u.Description, SizeBytes = bytes.Length, CreatedBy = u.CreatedBy, CreatedAt = time.GetUtcNow(),
        };
        try { await index.AddAsync(row, ct); }
        catch { await silo.PurgeAsync(stored.Id, CancellationToken.None); throw; }
        await silo.ClaimAsync(stored.Id, "kiln-template", u.Key, ct);
        return Info(row);
    }

    public async Task<TemplateInfo?> GetAsync(string key, OutputFormat format, int? version = null, CancellationToken ct = default)
    {
        tenant.RequireTenantId();
        if (await index.GetAsync(key, format, version, ct) is { } row) return Info(row);
        return version is null && builtIns.FirstOrDefault(b => b.Key == key && b.Format == format) is { } b ? new TemplateInfo(b.Key, b.Format, 0, b.Description, b.Content.Length, null, DateTimeOffset.MinValue, BuiltIn: true) : null;
    }

    public async Task<string?> ReadContentAsync(string key, OutputFormat format, int? version = null, CancellationToken ct = default)
    {
        if (tenant.TenantId is not null && await index.GetAsync(key, format, version, ct) is { } row)
        {
            await using var read = await silo.OpenReadAsync(row.SiloObjectId, ct) ?? throw new KilnException($"The stored body of template '{key}' v{row.Version} is unavailable (quarantined or removed).");
            using var reader = new StreamReader(read.Content);
            return await reader.ReadToEndAsync(ct);
        }
        return version is null ? builtIns.FirstOrDefault(b => b.Key == key && b.Format == format)?.Content : null;
    }

    public async Task<IReadOnlyList<TemplateInfo>> ListAsync(CancellationToken ct = default)
    {
        tenant.RequireTenantId();
        var mine = (await index.ListAsync(ct)).Select(Info).ToList();
        var shadowed = mine.Select(m => (m.Key, m.Format)).ToHashSet();
        return [.. mine.Concat(builtIns.Where(b => !shadowed.Contains((b.Key, b.Format))).Select(b => new TemplateInfo(b.Key, b.Format, 0, b.Description, b.Content.Length, null, DateTimeOffset.MinValue, BuiltIn: true)))
            .OrderBy(t => t.Key, StringComparer.Ordinal).ThenBy(t => t.Format)];
    }

    public async Task<IReadOnlyList<TemplateInfo>> ListVersionsAsync(string key, OutputFormat format, CancellationToken ct = default)
    {
        tenant.RequireTenantId();
        return [.. (await index.ListVersionsAsync(key, format, ct)).Select(Info)];
    }

    public async Task<bool> DeleteAsync(string key, OutputFormat format, CancellationToken ct = default)
    {
        tenant.RequireTenantId();
        var rows = await index.DeleteAsync(key, format, ct);
        foreach (var r in rows) await silo.PurgeAsync(r.SiloObjectId, ct);
        return rows.Count > 0;
    }

    private static TemplateInfo Info(TemplateRow r) => new(r.Key, r.Format, r.Version, r.Description, r.SizeBytes, r.CreatedBy, r.CreatedAt);
}
