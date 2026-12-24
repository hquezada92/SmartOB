namespace SmartOB.SharedKernel.Security;

public static class SmartObRoles
{
    public const string AppAdmin = "AppAdmin";
    public const string TenantAdmin = "TenantAdmin";
    public const string Approver = "Approver";
    public const string Technician = "Technician";

    public static readonly IReadOnlyList<string> All =
    [
        AppAdmin,
        TenantAdmin,
        Approver,
        Technician,
    ];

    public static readonly IReadOnlyList<string> TenantAssignable =
    [
        TenantAdmin,
        Approver,
        Technician,
    ];
}
