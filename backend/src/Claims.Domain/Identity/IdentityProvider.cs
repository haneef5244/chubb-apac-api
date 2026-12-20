namespace Claims.Domain.Identity;

/// <summary>How a user logs in.</summary>
public enum IdentityProvider
{
    /// <summary>Email + password checked by our API (claimants).</summary>
    Local = 1,

    /// <summary>Microsoft sign-in; matched by the token's <c>oid</c> (staff).</summary>
    AzureAd = 2,
}
