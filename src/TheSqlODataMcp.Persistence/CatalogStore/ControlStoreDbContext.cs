using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Persistence.Security;

namespace TheSqlODataMcp.Persistence.CatalogStore;

/// <summary>
/// EF Core access to the SQLite control store (see docs/architecture.md's "Persistence" section).
/// Hosts catalog revisions, OpenIddict state (SQL-09, ADR 0023), hashed approval tokens, the minimal admin
/// audit trail and the Data Protection key ring, all in the one SQLite control store. It never stores
/// query results, metrics or saved queries.
/// </summary>
public sealed class ControlStoreDbContext(DbContextOptions<ControlStoreDbContext> options) : DbContext(options)
{
    public DbSet<StoredCatalogRevision> CatalogRevisions => Set<StoredCatalogRevision>();

    public DbSet<StoredOverlaySource> OverlaySources => Set<StoredOverlaySource>();

    public DbSet<StoredApprovalToken> ApprovalTokens => Set<StoredApprovalToken>();

    public DbSet<StoredAdminAuditEvent> AdminAuditEvents => Set<StoredAdminAuditEvent>();

    public DbSet<StoredDataProtectionKey> DataProtectionKeys => Set<StoredDataProtectionKey>();

    public DbSet<StoredCryptographicKey> CryptographicKeys => Set<StoredCryptographicKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // OpenIddict applications, authorizations, scopes and tokens live in this same context. Calling it here
        // (not through the options builder) keeps the model identical for every way of constructing the context.
        modelBuilder.UseOpenIddict();

        modelBuilder.Entity<StoredApprovalToken>(entity =>
        {
            entity.ToTable("ApprovalTokens");
            entity.HasKey(token => token.Id);
            entity.Property(token => token.Name).HasMaxLength(ApprovalTokenStore.MaxNameLength).IsRequired();
            entity.Property(token => token.TokenHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(token => token.TokenHash).IsUnique();
        });

        modelBuilder.Entity<StoredAdminAuditEvent>(entity =>
        {
            entity.ToTable("AdminAuditEvents");
            entity.HasKey(entry => entry.Id);
            entity.Property(entry => entry.Action).HasMaxLength(64).IsRequired();
            entity.Property(entry => entry.Outcome).HasMaxLength(64).IsRequired();
            entity.Property(entry => entry.DetailsJson).IsRequired();
        });

        modelBuilder.Entity<StoredCryptographicKey>(entity =>
        {
            entity.ToTable("CryptographicKeys");
            entity.HasKey(key => key.Id);
            entity.Property(key => key.Purpose).HasMaxLength(32).IsRequired();
            entity.Property(key => key.EncryptedMaterial).IsRequired();
            entity.HasIndex(key => key.Purpose);
        });

        modelBuilder.Entity<StoredDataProtectionKey>(entity =>
        {
            entity.ToTable("DataProtectionKeys");
            entity.HasKey(key => key.Id);
            entity.Property(key => key.FriendlyName).HasMaxLength(200).IsRequired();
            entity.Property(key => key.Xml).IsRequired();
            entity.HasIndex(key => key.FriendlyName).IsUnique();
        });

        modelBuilder.Entity<StoredOverlaySource>(entity =>
        {
            entity.ToTable("OverlaySources");
            entity.HasKey(source => source.Id);
            entity.Property(source => source.MarkdownText).IsRequired();
        });

        modelBuilder.Entity<StoredCatalogRevision>(entity =>
        {
            entity.ToTable("CatalogRevisions");
            entity.HasKey(revision => revision.Id);
            entity.Property(revision => revision.Status).HasConversion<string>().IsRequired();
            entity.Property(revision => revision.CreatedAt).IsRequired();
            entity.Property(revision => revision.TechnicalHash).IsRequired();
            entity.Property(revision => revision.TechnicalCatalogJson).IsRequired();
        });
    }
}
