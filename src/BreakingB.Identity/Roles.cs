namespace BreakingB.Identity;

/// <summary>The app roles (IAM-02), as their values appear in tokens.</summary>
public static class Roles
{
    public const string Admin = "Admin";
    public const string ApiClient = "ApiClient";
    public const string BatchClient = "BatchClient";
    public const string User = "User";
}

/// <summary>The authorization policies, one per row of the role table in docs/specification/security.md.</summary>
public static class Policies
{
    /// <summary>Search, price, explain and read the catalog: people and API clients.</summary>
    public const string Read = "read";

    /// <summary>Ask for a catalog load: people, and API clients an Admin enabled (checked by the endpoint).</summary>
    public const string Load = "load";

    /// <summary>Bulk jobs, each identity its own (BULK-09): people and the Batch client role, never API clients.</summary>
    public const string Jobs = "jobs";

    /// <summary>Administration (section 11 of the spec): Admins, in the web app only.</summary>
    public const string Admin = "admin";
}
