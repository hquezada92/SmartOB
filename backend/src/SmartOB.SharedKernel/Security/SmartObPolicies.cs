namespace SmartOB.SharedKernel.Security;

public static class SmartObPolicies
{
    public const string AppAdminOnly = "AppAdminOnly";
    public const string TenantAdminOrAbove = "TenantAdminOrAbove";
    public const string ApproverOrAbove = "ApproverOrAbove";
    public const string TechnicianOrAbove = "TechnicianOrAbove";
    public const string AnyAuthenticated = "AnyAuthenticated";
}
