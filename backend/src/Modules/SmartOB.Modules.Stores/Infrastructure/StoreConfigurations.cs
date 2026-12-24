using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartOB.Modules.Stores.Domain;

namespace SmartOB.Modules.Stores.Infrastructure;

internal sealed class CountryConfiguration : IEntityTypeConfiguration<Country>
{
    public static readonly Guid ElSalvadorId = Guid.Parse("11111111-1111-1111-1111-111111111101");
    public static readonly Guid UnitedStatesId = Guid.Parse("11111111-1111-1111-1111-111111111102");

    public void Configure(EntityTypeBuilder<Country> builder)
    {
        builder.ToTable("countries");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Code).HasMaxLength(8).IsRequired();
        builder.Property(c => c.Name).HasMaxLength(120).IsRequired();
        builder.Property(c => c.CurrencyCode).HasMaxLength(8).IsRequired();
        builder.HasIndex(c => c.Code).IsUnique();

        builder.HasData(
            new Country { Id = ElSalvadorId, Code = "SV", Name = "El Salvador", CurrencyCode = "USD", IsEnabled = true },
            new Country { Id = UnitedStatesId, Code = "US", Name = "United States", CurrencyCode = "USD", IsEnabled = true });
    }
}

internal sealed class StoreConfigConfiguration : IEntityTypeConfiguration<StoreConfig>
{
    public void Configure(EntityTypeBuilder<StoreConfig> builder)
    {
        builder.ToTable("store_configs");
        builder.HasKey(s => s.Id);

        builder.Property(s => s.Name).HasMaxLength(150).IsRequired();
        builder.Property(s => s.BaseUrl).HasMaxLength(500).IsRequired();
        builder.Property(s => s.CountryCode).HasMaxLength(8).IsRequired();
        builder.Property(s => s.AutoPurchaseEndpointUrl).HasMaxLength(500);
        builder.Property(s => s.AccountUsername).HasMaxLength(1024);
        builder.Property(s => s.AccountSecret).HasMaxLength(2048);
        builder.Property(s => s.Notes).HasMaxLength(1000);

        // TenantId-leading composite indexes for RLS + priority sorting
        builder.HasIndex(s => new { s.TenantId, s.CountryCode, s.LookupPriority });
        builder.HasIndex(s => new { s.TenantId, s.IsEnabled });
    }
}
