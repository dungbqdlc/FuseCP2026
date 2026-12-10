using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using OpenHost.Contracts;

namespace OpenHost.Providers.Linux;

/// <summary>PowerDNS Authoritative through its HTTP API (works whether PowerDNS runs on Linux or elsewhere).</summary>
public sealed class PowerDnsServer : IDnsServer
{
    private static readonly HashSet<string> Supported = ["A", "AAAA", "CNAME", "MX", "TXT", "SRV", "CAA", "NS"];
    private static readonly HashSet<string> HostnameContent = ["CNAME", "MX", "NS", "SRV"];
    private readonly PowerDnsSettings _settings;
    private readonly HttpClient _http;

    public PowerDnsServer(PowerDnsSettings settings, HttpMessageHandler? handler = null)
    {
        _settings = settings;
        _http = new HttpClient(handler ?? new HttpClientHandler()) { BaseAddress = new Uri(settings.ApiUrl.TrimEnd('/') + "/") };
        _http.DefaultRequestHeaders.Add("X-API-Key", settings.ApiKey);
    }

    private string ZoneUrl(string zone) => $"api/v1/servers/{_settings.ServerId}/zones/{zone}.";

    public async Task ApplyZoneAsync(string zone, IReadOnlyList<DnsRecordSpec> records, CancellationToken ct)
    {
        Names.Require(Names.IsDomain(zone), "zone");
        var existing = await GetZoneAsync(zone, ct);
        if (existing is null)
        {
            var create = await _http.PostAsJsonAsync($"api/v1/servers/{_settings.ServerId}/zones", new
            {
                name = zone + ".",
                kind = "Native",
                nameservers = _settings.Nameservers,
                soa_edit_api = "DEFAULT",
                rrsets = SoaFor(zone),
            }, ct);
            await EnsureOk(create, "create zone");
            existing = await GetZoneAsync(zone, ct) ?? throw new InvalidOperationException("Zone vanished after creation.");
        }

        var desired = ToRrSets(zone, records);
        var keep = existing.RrSets.Where(r => IsProviderManaged(zone, r)).Select(r => (r.Name, r.Type)).ToHashSet();
        var desiredKeys = desired.Select(r => (r.Name, r.Type)).ToHashSet();

        var changes = new List<object>();
        foreach (var r in existing.RrSets.Where(r => !keep.Contains((r.Name, r.Type)) && !desiredKeys.Contains((r.Name, r.Type))))
            changes.Add(new { name = r.Name, type = r.Type, changetype = "DELETE" });
        foreach (var r in desired.Where(r => !keep.Contains((r.Name, r.Type))))
            changes.Add(new { name = r.Name, type = r.Type, ttl = r.Ttl, changetype = "REPLACE", records = r.Records.Select(c => new { content = c, disabled = false }) });

        if (changes.Count == 0) return;
        var patch = await _http.PatchAsJsonAsync(ZoneUrl(zone), new { rrsets = changes }, ct);
        await EnsureOk(patch, "update records");
    }

    public async Task DeleteZoneAsync(string zone, CancellationToken ct)
    {
        Names.Require(Names.IsDomain(zone), "zone");
        var res = await _http.DeleteAsync(ZoneUrl(zone), ct);
        if (res.StatusCode != HttpStatusCode.NotFound) await EnsureOk(res, "delete zone");
    }

    public async Task<IReadOnlyList<DnsRecordSpec>> GetRecordsAsync(string zone, CancellationToken ct)
    {
        var z = await GetZoneAsync(zone, ct);
        if (z is null) return [];
        return z.RrSets.SelectMany(r => r.Records.Select(c => new DnsRecordSpec(Relative(zone, r.Name), r.Type, c.Content, r.Ttl))).ToList();
    }

    /// <summary>A real SOA (primary NS + hostmaster) instead of PowerDNS's "a.misconfigured.dns.server.invalid" default.</summary>
    private object[] SoaFor(string zone)
    {
        if (_settings.Nameservers.Length == 0) return [];
        var primary = _settings.Nameservers[0].TrimEnd('.') + ".";
        var mbox = string.IsNullOrWhiteSpace(_settings.Hostmaster) ? $"hostmaster.{zone}." : _settings.Hostmaster.Replace('@', '.').TrimEnd('.') + ".";
        var serial = DateTime.UtcNow.ToString("yyyyMMdd") + "01";
        return [new { name = zone + ".", type = "SOA", ttl = 3600, changetype = "REPLACE",
            records = new[] { new { content = $"{primary} {mbox} {serial} 10800 3600 604800 3600", disabled = false } } }];
    }

    private static bool IsProviderManaged(string zone, RrSet r) => r.Name == zone + "." && r.Type is "SOA" or "NS";

    internal static List<(string Name, string Type, int Ttl, List<string> Records)> ToRrSets(string zone, IReadOnlyList<DnsRecordSpec> records)
    {
        var result = new List<(string, string, int, List<string>)>();
        foreach (var g in records.GroupBy(r => (Name: Fqdn(zone, r.Name), Type: r.Type.ToUpperInvariant())))
        {
            if (!Supported.Contains(g.Key.Type)) throw new ArgumentException($"Record type {g.Key.Type} is not supported.");
            if (g.Key.Type == "NS" && g.Key.Name == zone + ".") throw new ArgumentException("Apex NS records are managed by the DNS server.");
            result.Add((g.Key.Name, g.Key.Type, g.Min(r => r.Ttl), g.Select(r => Content(zone, r with { Type = g.Key.Type })).Distinct().ToList()));
        }
        return result;
    }

    internal static string Fqdn(string zone, string name)
    {
        name = name.Trim().TrimEnd('.').ToLowerInvariant();
        if (name is "" or "@") return zone + ".";
        if (name == zone || name.EndsWith("." + zone)) name = name == zone ? "" : name[..^(zone.Length + 1)];
        if (name.Length == 0) return zone + ".";
        var labels = name.Split('.');
        // Labels may hold underscores (_dmarc, _sip._tcp); "*" is allowed only as the first label.
        for (var i = 0; i < labels.Length; i++)
        {
            var l = labels[i];
            var ok = (i == 0 && l == "*") || (l.Length is > 0 and <= 63 && l.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_') && l[0] != '-' && l[^1] != '-');
            Names.Require(ok, "record name");
        }
        return $"{name}.{zone}.";
    }

    internal static string Content(string zone, DnsRecordSpec r)
    {
        var c = r.Content.Trim();
        if (c.Any(char.IsControl)) throw new ArgumentException("Record content contains control characters.");
        switch (r.Type)
        {
            case "A": Names.Require(IPAddress.TryParse(c, out var a4) && a4.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork, "IPv4 address"); break;
            case "AAAA": Names.Require(IPAddress.TryParse(c, out var a6) && a6.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6, "IPv6 address"); break;
            case "TXT": if (!c.StartsWith('"')) c = "\"" + c.Replace("\"", "\\\"") + "\""; break;
        }
        if (HostnameContent.Contains(r.Type)) c = Target(zone, c);
        if (r.Type is "MX" or "SRV") c = $"{r.Priority ?? 10} {c}";
        return c;
    }

    /// <summary>Hostname targets: "@" is the apex, a bare label is inside the zone, anything with a dot is absolute.</summary>
    internal static string Target(string zone, string c)
    {
        var parts = c.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var host = parts[^1].ToLowerInvariant();
        host = host == "@" ? zone + "." : host.EndsWith('.') ? host : host.Contains('.') ? host + "." : $"{host}.{zone}.";
        parts[^1] = host;
        return string.Join(' ', parts);
    }

    private static string Relative(string zone, string fqdn)
    {
        var n = fqdn.TrimEnd('.');
        return n == zone ? "@" : n.EndsWith("." + zone) ? n[..^(zone.Length + 1)] : n;
    }

    private async Task<Zone?> GetZoneAsync(string zone, CancellationToken ct)
    {
        var res = await _http.GetAsync(ZoneUrl(zone), ct);
        if (res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity) return null;
        await EnsureOk(res, "read zone");
        return await res.Content.ReadFromJsonAsync<Zone>(ct);
    }

    private static async Task EnsureOk(HttpResponseMessage res, string what)
    {
        if (res.IsSuccessStatusCode) return;
        var body = await res.Content.ReadAsStringAsync();
        throw new InvalidOperationException($"PowerDNS could not {what}: HTTP {(int)res.StatusCode} {body}");
    }

    private sealed record Zone([property: JsonPropertyName("rrsets")] List<RrSet> RrSets);
    private sealed record RrSet(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("ttl")] int Ttl,
        [property: JsonPropertyName("records")] List<RecordContent> Records);
    private sealed record RecordContent([property: JsonPropertyName("content")] string Content);
}
