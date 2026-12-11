using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace OpenHost.Agent;

/// <summary>What the agent stores after enrollment: panel URL, its identity and the CA that issued it.</summary>
public sealed class AgentState
{
    public required string PanelUrl { get; init; }
    public required Guid ServerId { get; init; }
    /// <summary>Accept a self-signed panel HTTPS certificate. For labs only.</summary>
    public bool AllowUntrustedPanelCertificate { get; init; }

    public static string DefaultDataDir() => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenHost", "Agent")
        : "/var/lib/openhost-agent";

    public static string StatePath(string dir) => Path.Combine(dir, "agent.json");
    public static string CertPath(string dir) => Path.Combine(dir, "agent.crt");
    public static string KeyPath(string dir) => Path.Combine(dir, "agent.key");
    public static string CaPath(string dir) => Path.Combine(dir, "panel-ca.crt");

    public static AgentState? Load(string dir) =>
        File.Exists(StatePath(dir)) ? JsonSerializer.Deserialize<AgentState>(File.ReadAllText(StatePath(dir))) : null;

    public void Save(string dir) =>
        File.WriteAllText(StatePath(dir), JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));

    public static X509Certificate2 LoadClientCertificate(string dir)
    {
        using var pem = X509Certificate2.CreateFromPemFile(CertPath(dir), KeyPath(dir));
        // Windows SChannel cannot use an ephemeral PEM key for client auth; round-trip through PKCS#12.
        return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
    }
}
