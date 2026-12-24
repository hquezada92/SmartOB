using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartOB.Modules.Orders.Domain;

namespace SmartOB.Modules.Orders.Infrastructure;

internal sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.ToTable("orders");
        builder.HasKey(o => o.Id);

        builder.Property(o => o.OrderNumber).HasMaxLength(64).IsRequired();
        builder.Property(o => o.Title).HasMaxLength(200).IsRequired();
        builder.Property(o => o.CountryCode).HasMaxLength(8).IsRequired();
        builder.Property(o => o.Notes).HasMaxLength(2000);
        builder.Property(o => o.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(o => o.SecondaryMatchPreference).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(o => o.RequestedByUserId).HasMaxLength(128);
        builder.Property(o => o.ReviewedByUserId).HasMaxLength(128);
        builder.Property(o => o.ReviewNotes).HasMaxLength(2000);
        builder.Property(o => o.TotalAmount).HasPrecision(18, 2);
        builder.Property(o => o.CurrencyCode).HasMaxLength(8).IsRequired();

        builder.HasMany(o => o.Items)
            .WithOne(i => i.Order)
            .HasForeignKey(i => i.OrderId)
            .OnDelete(DeleteBehavior.Cascade);

        // TenantId-leading composite indexes for RLS + listing/filtering
        builder.HasIndex(o => new { o.TenantId, o.CreatedAt });
        builder.HasIndex(o => new { o.TenantId, o.Status, o.CreatedAt });
        builder.HasIndex(o => new { o.TenantId, o.OrderNumber }).IsUnique();
    }
}

internal sealed class OrderItemConfiguration : IEntityTypeConfiguration<OrderItem>
{
    public void Configure(EntityTypeBuilder<OrderItem> builder)
    {
        builder.ToTable("order_items");
        builder.HasKey(i => i.Id);

        builder.Property(i => i.ItemName).HasMaxLength(200).IsRequired();
        builder.Property(i => i.Description).HasMaxLength(2000);
        builder.Property(i => i.SecondaryMatchOverride).HasConversion<string>().HasMaxLength(32);
        builder.Property(i => i.PhotoFileName).HasMaxLength(260);
        builder.Property(i => i.PhotoContentType).HasMaxLength(128);
        builder.Property(i => i.PhotoStorageKey).HasMaxLength(512);
        builder.Property(i => i.PhotoStorageBucket).HasMaxLength(128);
        builder.Property(i => i.PhotoSha256Hash).HasMaxLength(128);
        builder.Property(i => i.UnitPrice).HasPrecision(18, 2);
        builder.Property(i => i.LineTotal).HasPrecision(18, 2);
        builder.Property(i => i.PurchaseStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(i => i.ExternalPurchaseReference).HasMaxLength(128);
        builder.Property(i => i.PurchaseMessage).HasMaxLength(1000);

        builder.HasMany(i => i.Matches)
            .WithOne(m => m.OrderItem)
            .HasForeignKey(m => m.OrderItemId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(i => new { i.TenantId, i.OrderId });
    }
}

internal sealed class ProductMatchConfiguration : IEntityTypeConfiguration<ProductMatch>
{
    public void Configure(EntityTypeBuilder<ProductMatch> builder)
    {
        builder.ToTable("product_matches");
        builder.HasKey(m => m.Id);

        builder.Property(m => m.StoreName).HasMaxLength(150).IsRequired();
        builder.Property(m => m.ProductTitle).HasMaxLength(300).IsRequired();
        builder.Property(m => m.ProductSku).HasMaxLength(128).IsRequired();
        builder.Property(m => m.ProductUrl).HasMaxLength(1000).IsRequired();
        builder.Property(m => m.Price).HasPrecision(18, 2);
        builder.Property(m => m.CurrencyCode).HasMaxLength(8).IsRequired();
        builder.Property(m => m.MatchCategory).HasMaxLength(32).IsRequired();
        builder.Property(m => m.ConfidenceScore).HasPrecision(5, 4);
        builder.Property(m => m.AiReasoning).HasMaxLength(1000);

        builder.HasIndex(m => new { m.TenantId, m.OrderItemId, m.MatchCategory });
    }
}
