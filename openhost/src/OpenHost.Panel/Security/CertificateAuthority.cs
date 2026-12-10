using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;

namespace OpenHost.Panel.Security;

/// <summary>
/// The panel's private CA. It signs one client certificate per agent at enrollment;
/// agents then authenticate every gRPC connection with that certificate (mTLS).
/// </summary>
public class CertificateAuthority
{
    private readonly X509Certificate2 _ca;

    public CertificateAuthority(IOptions<PanelOptions> options, ILogger<CertificateAuthority> log)
    {
        var dir = Path.GetFullPath(options.Value.DataDir);
        Directory.CreateDirectory(dir);
        var certPath = Path.Combine(dir, "agent-ca.crt");
        var keyPath = Path.Combine(dir, "agent-ca.key");

        if (File.Exists(certPath) && File.Exists(keyPath))
        {
            _ca = X509Certificate2.CreateFromPemFile(certPath, keyPath);
        }
        else
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var req = new CertificateRequest("CN=OpenHost Agent CA", key, HashAlgorithmName.SHA256);
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
            _ca = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
            File.WriteAllText(certPath, _ca.ExportCertificatePem());
            File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem());
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            log.LogInformation("Created agent CA at {Path}", certPath);
        }
    }

    public string CaCertificatePem => _ca.ExportCertificatePem();

    /// <summary>Signs an agent's CSR. The subject is forced to the server id; the agent's requested subject is ignored.</summary>
    public X509Certificate2 SignAgentCsr(string csrPem, Guid serverId)
    {
        var csr = CertificateRequest.LoadSigningRequestPem(csrPem, HashAlgorithmName.SHA256,
            CertificateRequestLoadOptions.Default, RSASignaturePadding.Pkcs1);

        var req = new CertificateRequest(new X500DistinguishedName($"CN={serverId}"), csr.PublicKey, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.2")], false)); // clientAuth
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(_ca, true, false));

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F; // keep it positive
        using var caKey = _ca.GetECDsaPrivateKey()!;
        var gen = X509SignatureGenerator.CreateForECDsa(caKey);
        return req.Create(_ca.SubjectName, gen, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1), serial);
    }

    /// <summary>True when <paramref name="cert"/> was issued by this CA and is in its validity window.</summary>
    public bool IsIssuedByUs(X509Certificate2 cert)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(_ca);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // revocation = clearing the thumbprint on the server row
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
        return chain.Build(cert);
    }

    public static string Thumbprint(X509Certificate2 cert) => cert.GetCertHashString(HashAlgorithmName.SHA256);
}
