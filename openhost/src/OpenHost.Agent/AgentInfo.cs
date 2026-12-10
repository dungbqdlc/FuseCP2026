using System.Reflection;
using OpenHost.Contracts;

namespace OpenHost.Agent;

public static class AgentInfo
{
    public static string Os => OperatingSystem.IsWindows() ? AgentOs.Windows : AgentOs.Linux;
    public static string Version =>
        typeof(AgentInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";
}
