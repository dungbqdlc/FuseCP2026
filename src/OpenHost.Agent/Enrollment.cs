using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace OpenHost.Agent;

/// <summary>Trades a one-time token for a client certificate signed by the panel's CA.</summary>
public static class Enrollment
{
    private sealed record EnrollRequest(string Token, string CsrPem);
    private sealed record EnrollResponse(Guid ServerId, string CertificatePem, string CaCertificatePem);

    public static async Task<AgentState> EnrollAsync(string panelUrl, string token, string dataDir, bool allowUntrusted,
        HttpMessageHandler? handler = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(dataDir);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var csr = new CertificateRequest($"CN={Environment.MachineName}", key, HashAlgorithmName.SHA256).CreateSigningRequestPem();

        handler ??= new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = allowUntrusted ? HttpClientHandler.DangerousAcceptAnyServerCertificateValidator : null,
        };
        using var http = new HttpClient(handler) { BaseAddress = new Uri(panelUrl.TrimEnd('/') + "/") };
        var resp = await http.PostAsJsonAsync("api/agent/enroll", new EnrollRequest(token, csr), ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Enrollment failed: HTTP {(int)resp.StatusCode}. The token may be wrong, used or expired.");
        var body = await resp.Content.ReadFromJsonAsync<EnrollResponse>(ct) ?? throw new InvalidOperationException("Empty enrollment response.");

        File.WriteAllText(AgentState.KeyPath(dataDir), key.ExportPkcs8PrivateKeyPem());
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(AgentState.KeyPath(dataDir), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.WriteAllText(AgentState.CertPath(dataDir), body.CertificatePem);
        File.WriteAllText(AgentState.CaPath(dataDir), body.CaCertificatePem);

        var state = new AgentState { PanelUrl = panelUrl.TrimEnd('/'), ServerId = body.ServerId, AllowUntrustedPanelCertificate = allowUntrusted };
        state.Save(dataDir);
        return state;
    }
}
