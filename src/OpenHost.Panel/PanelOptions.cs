namespace OpenHost.Panel;

public class PanelOptions
{
    public const string Section = "Panel";

    /// <summary>Where the panel keeps its CA key and other local state.</summary>
    public string DataDir { get; set; } = "data";
    /// <summary>URL agents use to reach the panel; shown in the install command.</summary>
    public string PublicUrl { get; set; } = "https://localhost:5001";
    public int EnrollmentTokenMinutes { get; set; } = 60;
    public int AgentHeartbeatSeconds { get; set; } = 30;
    /// <summary>Per client IP, for login and agent enrollment.</summary>
    public int LoginAttemptsPerMinute { get; set; } = 10;

    public JwtOptions Jwt { get; set; } = new();
    public BootstrapOptions Bootstrap { get; set; } = new();
}

public class JwtOptions
{
    /// <summary>HMAC key, at least 32 bytes. Must be set outside Development.</summary>
    public string Key { get; set; } = "";
    public string Issuer { get; set; } = "openhost";
    public int AccessTokenMinutes { get; set; } = 60;
}

public class BootstrapOptions
{
    /// <summary>Created on first start when the database has no users.</summary>
    public string AdminUsername { get; set; } = "admin";
    public string? AdminPassword { get; set; }
}
