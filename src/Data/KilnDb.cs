using Microsoft.EntityFrameworkCore;
using Bedrock;

namespace Kiln.Data;

public class TemplateRow : ITenantScoped
{
    public Guid Id { get; set; }
    public string TenantId { get; set; } = "";
    public string Key { get; set; } = "";
    public OutputFormat Format { get; set; }
    public int Version { get; set; }
    /// <summary>The template body lives in Silo (scanned, optionally encrypted); this row is the per-tenant reference to it.</summary>
    public Guid SiloObjectId { get; set; }
    public string? Description { get; set; }
    public long SizeBytes { get; set; }
    public string? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class KilnDb(DbContextOptions<KilnDb> options, ITenantContext tenant) : BedrockDbContext(options, tenant)
{
    public DbSet<TemplateRow> Templates => Set<TemplateRow>();

    protected override void OnModelCreating(ModelBuilder mb)
    {
        mb.Entity<TemplateRow>(e =>
        {
            e.ToTable("kiln_templates"); e.HasKey(x => x.Id);
            e.Property(x => x.Key).HasMaxLength(100); e.Property(x => x.Description).HasMaxLength(500); e.Property(x => x.Format).HasConversion<int>();
            e.HasIndex(x => new { x.TenantId, x.Key, x.Format, x.Version }).IsUnique();
        });
        base.OnModelCreating(mb);
    }

    public string GenerateSchemaScript() => this.GenerateScript();
}

public interface IKilnDbFactory { KilnDb CreateTenant(); }

internal sealed class BedrockKilnDbFactory(IBedrockDbContextFactory<KilnDb> inner) : IKilnDbFactory
{
    public KilnDb CreateTenant() => inner.CreateTenant();
}
