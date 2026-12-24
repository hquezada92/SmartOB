using SmartOB.SharedKernel.Domain;

namespace SmartOB.Modules.Tenancy.Domain;

public sealed class Tenant : AuditableEntity, ISoftDeletable
{
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string DefaultCountryCode { get; set; } = "SV";
    public bool IsActive { get; set; } = true;
    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}
