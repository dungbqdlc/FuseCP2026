using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using OpenHost.Contracts;

namespace OpenHost.Agent;

public static class AgentInfo
{
    public static string Os => OperatingSystem.IsWindows() ? AgentOs.Windows : AgentOs.Linux;
    public static string Version =>
        typeof(AgentInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    /// <summary>Usable unicast addresses, IPv4 first. Link-local and loopback are skipped.</summary>
    public static IEnumerable<string> IpAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(a => a.Address))
            .Where(a => (a.AddressFamily == AddressFamily.InterNetwork || (a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal)) && !System.Net.IPAddress.IsLoopback(a))
            .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .Select(a => a.ToString())
            .Distinct()
            .Take(16);
}
