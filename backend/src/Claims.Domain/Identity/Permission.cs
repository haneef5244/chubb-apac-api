namespace Claims.Domain.Identity;

/// <summary>An action a user may perform. Endpoints check permissions, never role names. Seeded via migration.</summary>
public sealed class Permission
{
    public const string ClaimsSubmit = "claims.submit";
    public const string ClaimsViewOwn = "claims.view-own";
    public const string NotificationsViewOwn = "notifications.view-own";
    public const string ClaimsViewAll = "claims.view-all";
    public const string ClaimsDecideAssigned = "claims.decide-assigned";
    public const string ClaimsDecideAny = "claims.decide-any";
    public const string OverviewView = "overview.view";
    public const string StaffManage = "staff.manage";

    public int Id { get; private set; }

    public string Name { get; private set; } = null!;

    private Permission() { } // EF Core
}
