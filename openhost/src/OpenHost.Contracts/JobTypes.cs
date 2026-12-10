namespace OpenHost.Contracts;

/// <summary>Job types understood by agents. Providers add their own (e.g. "web.site.create").</summary>
public static class JobTypes
{
    public const string SystemPing = "system.ping";
    public const string SystemInfo = "system.info";
}

public static class AgentOs
{
    public const string Linux = "linux";
    public const string Windows = "windows";
}
