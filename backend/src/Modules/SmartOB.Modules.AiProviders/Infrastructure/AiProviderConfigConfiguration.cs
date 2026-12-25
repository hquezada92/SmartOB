using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartOB.Modules.AiProviders.Domain;

namespace SmartOB.Modules.AiProviders.Infrastructure;

internal sealed class AiProviderConfigConfiguration : IEntityTypeConfiguration<AiProviderConfig>
{
    public void Configure(EntityTypeBuilder<AiProviderConfig> builder)
    {
        builder.ToTable("ai_provider_configs");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Name).HasMaxLength(150).IsRequired();
        builder.Property(x => x.ProviderKind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.BaseUrl).HasMaxLength(500);
        builder.Property(x => x.ModelName).HasMaxLength(150).IsRequired();
        builder.Property(x => x.ApiKey).HasMaxLength(2048).IsRequired();
        builder.Property(x => x.ApiKeyHint).HasMaxLength(32).IsRequired();
        builder.Property(x => x.MaxParallelStores).HasDefaultValue(2).IsRequired();
        builder.Property(x => x.CatalogCacheTtlHours).HasDefaultValue(48).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(32).IsRequired();
        builder.Property(x => x.RemainingCredits).HasPrecision(18, 4);
        builder.Property(x => x.CreditsCurrency).HasMaxLength(12);
        builder.Property(x => x.LastStatusMessage).HasMaxLength(500);

        // TenantId-leading composite indexes for RLS + query efficiency
        builder.HasIndex(x => new { x.TenantId, x.IsActive });
        builder.HasIndex(x => new { x.TenantId, x.Name });
    }
}
