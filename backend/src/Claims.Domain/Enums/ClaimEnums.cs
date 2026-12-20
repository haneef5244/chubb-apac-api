namespace Claims.Domain.Enums;

public enum ClaimStatus
{
    Submitted = 1,
    UnderReview = 2,
    Approved = 3,
    Rejected = 4,
}

public enum ClaimType
{
    Motor = 1,
    Property = 2,
}

/// <summary>Six countries. Placeholder codes: the brief doesn't name them.</summary>
public enum Market
{
    SG = 1,
    HK = 2,
    MY = 3,
    TH = 4,
    ID = 5,
    AU = 6,
}

/// <summary>Who caused a status change.</summary>
public enum ActorType
{
    Claimant = 1,
    Staff = 2,

    /// <summary>Automatic, e.g. assignment by ClaimAssigner. ActorId is null.</summary>
    System = 3,
}

public static class MarketExtensions
{
    /// <summary>Claim currency is derived from the market, never taken from user input.</summary>
    public static string Currency(this Market market) => market switch
    {
        Market.SG => "SGD",
        Market.HK => "HKD",
        Market.MY => "MYR",
        Market.TH => "THB",
        Market.ID => "IDR",
        Market.AU => "AUD",
        _ => throw new ArgumentOutOfRangeException(nameof(market), market, "Unknown market."),
    };

    /// <summary>
    /// Local time zone, so "today" means today in the claimant's country. APAC is ahead of UTC:
    /// at 07:00 in Singapore it's still yesterday in UTC.
    /// </summary>
    public static TimeZoneInfo TimeZone(this Market market) => TimeZoneInfo.FindSystemTimeZoneById(market switch
    {
        Market.SG => "Asia/Singapore",
        Market.HK => "Asia/Hong_Kong",
        Market.MY => "Asia/Kuala_Lumpur",
        Market.TH => "Asia/Bangkok",
        Market.ID => "Asia/Jakarta",
        Market.AU => "Australia/Sydney",
        _ => throw new ArgumentOutOfRangeException(nameof(market), market, "Unknown market."),
    });

    public static DateTimeOffset LocalTime(this Market market, DateTimeOffset utcNow) =>
        TimeZoneInfo.ConvertTime(utcNow, market.TimeZone());
}

public static class ClaimTypeExtensions
{
    /// <summary>Short code used in claim numbers.</summary>
    public static string Code(this ClaimType type) => type switch
    {
        ClaimType.Motor => "MTR",
        ClaimType.Property => "PRP",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown claim type."),
    };
}
