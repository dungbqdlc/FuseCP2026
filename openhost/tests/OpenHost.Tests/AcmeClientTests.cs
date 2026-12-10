using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenHost.Providers.Windows;

namespace OpenHost.Tests;

/// <summary>
/// Real ACME flow against Pebble (Let's Encrypt's test CA). Runs when OPENHOST_PEBBLE_DIRECTORY is set, e.g.
/// https://127.0.0.1:14000/dir, with pebble-challtestsrv answering every name with 127.0.0.1 and Pebble
/// checking HTTP-01 on OPENHOST_PEBBLE_HTTP_PORT (default 5002), which this test serves itself.
/// </summary>
public class AcmeClientTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "openhost-acme-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    internal static HttpClient PebbleHttp() => new(new HttpClientHandler
    {
        // Pebble's own HTTPS endpoint uses a throwaway certificate.
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
    });

    [Fact]
    public async Task Issues_a_certificate_over_http01()
    {
        var directory = Environment.GetEnvironmentVariable("OPENHOST_PEBBLE_DIRECTORY");
        if (string.IsNullOrEmpty(directory)) return; // Pebble not running
        var port = int.Parse(Environment.GetEnvironmentVariable("OPENHOST_PEBBLE_HTTP_PORT") ?? "5002");

        var tokens = new ConcurrentDictionary<string, string>();
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        var server = ServeAsync(listener, tokens, cts.Token);
        try
        {
            var settings = new AcmeSettings { Enabled = true, DirectoryUrl = directory, DataDir = _dir };
            var acme = new AcmeClient(settings, PebbleHttp());
            string[] domains = ["shop.openhost.test", "www.shop.openhost.test"];
            var issued = await acme.IssueAsync(domains,
                (t, k, _) => { tokens[t] = k; return Task.CompletedTask; },
                (t, _) => { tokens.TryRemove(t, out var _); return Task.CompletedTask; }, cts.Token);

            Assert.True(issued.Certificate.HasPrivateKey);
            Assert.Contains("shop.openhost.test", issued.Certificate.Subject);
            Assert.Contains("www.shop.openhost.test", issued.Certificate.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.DnsName, false) + string.Join(',', issued.Certificate.Extensions.OfType<System.Security.Cryptography.X509Certificates.X509SubjectAlternativeNameExtension>().SelectMany(e => e.EnumerateDnsNames())));
            Assert.NotEmpty(issued.Issuers);
            Assert.Empty(tokens); // challenge tokens are removed afterwards

            // Second order reuses the stored account key.
            Assert.Single(Directory.GetFiles(_dir, "account-*.pem"));
            var again = await acme.IssueAsync(["shop.openhost.test"],
                (t, k, _) => { tokens[t] = k; return Task.CompletedTask; },
                (t, _) => { tokens.TryRemove(t, out var _); return Task.CompletedTask; }, cts.Token);
            Assert.NotEqual(issued.Certificate.Thumbprint, again.Certificate.Thumbprint);
            Assert.Single(Directory.GetFiles(_dir, "account-*.pem"));
        }
        finally { cts.Cancel(); listener.Stop(); try { await server; } catch { } }
    }

    private static async Task ServeAsync(TcpListener listener, ConcurrentDictionary<string, string> tokens, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var requestLine = await reader.ReadLineAsync(ct) ?? "";
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(ct))) { }
            var path = requestLine.Split(' ').ElementAtOrDefault(1) ?? "";
            const string prefix = "/.well-known/acme-challenge/";
            var body = path.StartsWith(prefix) && tokens.TryGetValue(path[prefix.Length..], out var k) ? k : null;
            var resp = body is null ? "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                : $"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {Encoding.ASCII.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(resp), ct);
        }
    }
}
