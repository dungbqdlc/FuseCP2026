using System.Globalization;
using System.Xml.Linq;

namespace OpenHost.Providers.Windows;

// Server-wide settings of IIS, IIS FTP, PHP and SQL Server, changed from the panel's "service settings" tab.
// IIS settings are read with "appcmd list config ... /config:*" (effective values, defaults included)
// and written with "appcmd set config ... /commit:apphost"; IIS applies them without a restart.

internal static class AppCmdXml
{
    public static async Task<XElement> ListAsync(ICommandRunner run, IisSettings iis, CancellationToken ct, params string[] args)
    {
        var r = await run.RunCheckedAsync(iis.AppCmd, ["list", .. args, "/config:*"], ct: ct);
        return XElement.Parse(r.StdOut);
    }

    public static string? Attr(this XElement? e, string name) => e?.Attribute(name)?.Value;
    public static XElement? Find(this XElement root, string name) => root.DescendantsAndSelf(name).FirstOrDefault();

    public static string Minutes(string? timespan) =>
        timespan is not null && TimeSpan.TryParse(timespan, CultureInfo.InvariantCulture, out var t) ? ((long)t.TotalMinutes).ToString() : "";

    public static string TimeSpanOf(string minutes) => TimeSpan.FromMinutes(long.Parse(minutes)).ToString("c", CultureInfo.InvariantCulture);

    public static string Bool(string? v) => string.Equals(v, "true", StringComparison.OrdinalIgnoreCase) ? "on" : "off";
}

public sealed class IisConfigurator(IisSettings settings, ICommandRunner run) : IServiceConfigurator
{
    private const string Filtering = "system.webServer/security/requestFiltering";
    private const string Pools = "system.applicationHost/applicationPools";
    private const string Compression = "system.webServer/urlCompression";
    private const string Errors = "system.webServer/httpErrors";
    private const string FastCgi = "system.webServer/fastCgi";

    private static readonly SettingDef[] Defs =
    [
        new("maxAllowedContentLength", "Dung lượng upload tối đa", SettingKinds.Size, "28M", "Request Filtering, ví dụ 256M", 1024, 4L * 1024 * 1024 * 1024 - 1),
        new("idleTimeout", "App pool: dừng khi rảnh (phút)", SettingKinds.Int, "20", "0 = không dừng", 0, 43200),
        new("periodicRestart", "App pool: tái chế định kỳ (phút)", SettingKinds.Int, "1740", "0 = tắt", 0, 432000),
        new("queueLength", "App pool: hàng đợi request", SettingKinds.Int, "1000", null, 10, 65535),
        new("staticCompression", "Nén nội dung tĩnh", SettingKinds.Bool, "on"),
        new("dynamicCompression", "Nén nội dung động", SettingKinds.Bool, "off", "Cần tính năng Dynamic Content Compression"),
        new("errorMode", "Trang lỗi", SettingKinds.Enum, "DetailedLocalOnly", null, Options: ["DetailedLocalOnly", "Custom", "Detailed"]),
        new("phpActivityTimeout", "PHP: thời gian chờ hoạt động (giây)", SettingKinds.Int, "30", "FastCGI activityTimeout", 10, 3600),
        new("phpRequestTimeout", "PHP: thời gian chạy tối đa (giây)", SettingKinds.Int, "90", "FastCGI requestTimeout", 10, 604800),
        new("phpInstanceMaxRequests", "PHP: request trước khi tái chế php-cgi", SettingKinds.Int, "200", null, 1, 10000000),
        new("phpMaxInstances", "PHP: số tiến trình php-cgi", SettingKinds.Int, "4", "0 = tự động", 0, 10000),
    ];

    private static readonly Dictionary<string, string> FastCgiAttr = new()
    {
        ["phpActivityTimeout"] = "activityTimeout", ["phpRequestTimeout"] = "requestTimeout",
        ["phpInstanceMaxRequests"] = "instanceMaxRequests", ["phpMaxInstances"] = "maxInstances",
    };

    public string Id => "iis";
    public string Title => "IIS";
    public IReadOnlyList<SettingDef> Definitions => Defs;

    private Task<CommandResult> Set(CancellationToken ct, params string[] args) =>
        run.RunCheckedAsync(settings.AppCmd, ["set", "config", .. args, "/commit:apphost"], ct: ct);

    public async Task<ConfigGroup> ReadAsync(CancellationToken ct)
    {
        var filtering = await AppCmdXml.ListAsync(run, settings, ct, "config", $"/section:{Filtering}");
        var pools = await AppCmdXml.ListAsync(run, settings, ct, "config", $"/section:{Pools}");
        var compression = await AppCmdXml.ListAsync(run, settings, ct, "config", $"/section:{Compression}");
        var errors = await AppCmdXml.ListAsync(run, settings, ct, "config", $"/section:{Errors}");
        var fastCgi = await AppCmdXml.ListAsync(run, settings, ct, "config", $"/section:{FastCgi}");
        var defaults = pools.Find("applicationPoolDefaults");
        var php = PhpApplications(fastCgi).FirstOrDefault();
        var v = new Dictionary<string, string?>
        {
            ["maxAllowedContentLength"] = filtering.Find("requestLimits").Attr("maxAllowedContentLength") is { } b ? ConfigValues.FromBytes(long.Parse(b)) : null,
            ["idleTimeout"] = AppCmdXml.Minutes(defaults?.Element("processModel").Attr("idleTimeout")),
            ["periodicRestart"] = AppCmdXml.Minutes(defaults?.Element("recycling")?.Element("periodicRestart").Attr("time")),
            ["queueLength"] = defaults.Attr("queueLength"),
            ["staticCompression"] = AppCmdXml.Bool(compression.Find("urlCompression").Attr("doStaticCompression")),
            ["dynamicCompression"] = AppCmdXml.Bool(compression.Find("urlCompression").Attr("doDynamicCompression")),
            ["errorMode"] = errors.Find("httpErrors").Attr("errorMode"),
        };
        foreach (var (key, attr) in FastCgiAttr) v[key] = php.Attr(attr);
        var note = "Ghi applicationHost.config bằng appcmd; IIS áp dụng ngay, không cần khởi động lại.";
        if (settings.PhpVersions.Count > 0 && php is null) note += " Các mục PHP áp dụng cho mọi bản PHP trong providers.json.";
        return new ConfigGroup(Id, Title, "iis", Defs.Select(d => d.With(v.GetValueOrDefault(d.Key) is { Length: > 0 } x ? x : null)).ToArray(), note);
    }

    private IEnumerable<XElement> PhpApplications(XElement fastCgi) =>
        fastCgi.Descendants("application").Where(a => settings.PhpVersions.Values.Any(p => string.Equals(a.Attr("fullPath"), p, StringComparison.OrdinalIgnoreCase)));

    public async Task<string> ApplyAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var done = new List<string>();
        string? Get(string key) => values.TryGetValue(key, out var x) ? x : null;
        string Or(string? v, string def) => string.IsNullOrEmpty(v) ? def : v;

        if (Get("maxAllowedContentLength") is { } size)
        { await Set(ct, $"/section:{Filtering}", $"/requestLimits.maxAllowedContentLength:{ConfigValues.ToBytes(Or(size, "30000000"))}"); done.Add("upload"); }
        if (Get("idleTimeout") is { } idle)
        { await Set(ct, $"/section:{Pools}", $"/applicationPoolDefaults.processModel.idleTimeout:{AppCmdXml.TimeSpanOf(Or(idle, "20"))}"); done.Add("idleTimeout"); }
        if (Get("periodicRestart") is { } recycle)
        { await Set(ct, $"/section:{Pools}", $"/applicationPoolDefaults.recycling.periodicRestart.time:{AppCmdXml.TimeSpanOf(Or(recycle, "1740"))}"); done.Add("periodicRestart"); }
        if (Get("queueLength") is { } queue)
        { await Set(ct, $"/section:{Pools}", $"/applicationPoolDefaults.queueLength:{Or(queue, "1000")}"); done.Add("queueLength"); }
        if (Get("staticCompression") is { } sc)
        { await Set(ct, $"/section:{Compression}", $"/doStaticCompression:{Or(sc, "on") == "on"}"); done.Add("staticCompression"); }
        if (Get("dynamicCompression") is { } dc)
        { await Set(ct, $"/section:{Compression}", $"/doDynamicCompression:{Or(dc, "off") == "on"}"); done.Add("dynamicCompression"); }
        if (Get("errorMode") is { } mode)
        { await Set(ct, $"/section:{Errors}", $"/errorMode:{Or(mode, "DetailedLocalOnly")}"); done.Add("errorMode"); }

        var fastCgiChanges = FastCgiAttr.Where(kv => values.ContainsKey(kv.Key)).ToList();
        if (fastCgiChanges.Count > 0 && settings.PhpVersions.Count > 0)
        {
            var fastCgi = await AppCmdXml.ListAsync(run, settings, ct, "config", $"/section:{FastCgi}");
            foreach (var php in settings.PhpVersions.Values)
            {
                if (!File.Exists(php)) continue;
                if (!fastCgi.Descendants("application").Any(a => string.Equals(a.Attr("fullPath"), php, StringComparison.OrdinalIgnoreCase)))
                    await Set(ct, $"/section:{FastCgi}", $"/+[fullPath='{php}']");
                var defaults = new Dictionary<string, string> { ["activityTimeout"] = "30", ["requestTimeout"] = "90", ["instanceMaxRequests"] = "200", ["maxInstances"] = "4" };
                foreach (var (key, attr) in fastCgiChanges)
                    await Set(ct, $"/section:{FastCgi}", $"/[fullPath='{php}'].{attr}:{Or(values[key], defaults[attr])}");
            }
            done.Add("FastCGI");
        }
        return done.Count == 0 ? "IIS: không có thay đổi." : $"IIS: đã áp dụng ({string.Join(", ", done)}).";
    }
}

public sealed class IisFtpConfigurator(IisFtpSettings settings, IisSettings iis, ICommandRunner run) : IServiceConfigurator
{
    private const string Firewall = "system.ftpServer/firewallSupport";

    private static readonly SettingDef[] Defs =
    [
        new("passivePortRange", "Dải cổng FTP thụ động", SettingKinds.PortRange, null, "Ví dụ 30000-30100; mở dải này trên tường lửa"),
        new("externalIp4Address", "IP công khai cho chế độ thụ động", SettingKinds.Text, null, "Chỉ cần khi máy ở sau NAT"),
        new("maxConnections", "Số kết nối tối đa", SettingKinds.Int, null, null, 1, 1000000),
        new("controlChannelTimeout", "Ngắt khi không hoạt động (giây)", SettingKinds.Int, "120", null, 10, 86400),
    ];

    public string Id => "ftp";
    public string Title => "FTP (IIS)";
    public IReadOnlyList<SettingDef> Definitions => Defs;

    private async Task<XElement?> SiteAsync(CancellationToken ct)
    {
        var exists = await run.RunAsync(iis.AppCmd, ["list", "site", settings.SiteName], ct: ct);
        return exists.Ok && exists.StdOut.Length > 0 ? await AppCmdXml.ListAsync(run, iis, ct, "site", settings.SiteName) : null;
    }

    public async Task<ConfigGroup> ReadAsync(CancellationToken ct)
    {
        var fw = await AppCmdXml.ListAsync(run, iis, ct, "config", $"/section:{Firewall}");
        var low = fw.Find("firewallSupport").Attr("lowDataChannelPort");
        var high = fw.Find("firewallSupport").Attr("highDataChannelPort");
        var site = await SiteAsync(ct);
        var ftp = site?.Find("ftpServer");
        var maxConn = ftp?.Element("connections").Attr("maxConnections");
        var v = new Dictionary<string, string?>
        {
            ["passivePortRange"] = low is null or "0" || high is null or "0" ? null : $"{low}-{high}",
            ["externalIp4Address"] = ftp?.Element("firewallSupport").Attr("externalIp4Address"),
            ["maxConnections"] = maxConn == "4294967295" ? null : maxConn,
            ["controlChannelTimeout"] = ftp?.Element("connections").Attr("controlChannelTimeout"),
        };
        var note = site is null
            ? "Site FTP chưa được tạo (tạo tài khoản FTP đầu tiên trước); hiện chỉ đổi được dải cổng thụ động."
            : "Ghi cấu hình IIS FTP rồi khởi động lại dịch vụ FTP.";
        return new ConfigGroup(Id, Title, "ftp", Defs.Select(d => d.With(v[d.Key] is { Length: > 0 } x ? x : null)).ToArray(), note);
    }

    public async Task<string> ApplyAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var changed = false;
        if (values.TryGetValue("passivePortRange", out var range))
        {
            var (lo, hi) = range.Length == 0 ? ("0", "0") : (range.Split('-')[0], range.Split('-')[1]);
            await run.RunCheckedAsync(iis.AppCmd, ["set", "config", $"/section:{Firewall}", $"/lowDataChannelPort:{lo}", $"/highDataChannelPort:{hi}", "/commit:apphost"], ct: ct);
            changed = true;
        }
        var siteArgs = new List<string>();
        if (values.TryGetValue("externalIp4Address", out var ip)) siteArgs.Add($"/ftpServer.firewallSupport.externalIp4Address:{ip}");
        if (values.TryGetValue("maxConnections", out var max)) siteArgs.Add($"/ftpServer.connections.maxConnections:{(max.Length == 0 ? "4294967295" : max)}");
        if (values.TryGetValue("controlChannelTimeout", out var t)) siteArgs.Add($"/ftpServer.connections.controlChannelTimeout:{(t.Length == 0 ? "120" : t)}");
        if (siteArgs.Count > 0)
        {
            if (await SiteAsync(ct) is null) throw new InvalidOperationException("Site FTP chưa được tạo: tạo tài khoản FTP đầu tiên trước.");
            await run.RunCheckedAsync(iis.AppCmd, ["set", "site", settings.SiteName, .. siteArgs], ct: ct);
            changed = true;
        }
        if (!changed) return "FTP: không có thay đổi.";
        await run.RunAsync("net", ["stop", "ftpsvc"], ct: ct);
        await run.RunCheckedAsync("net", ["start", "ftpsvc"], ct: ct);
        return "FTP: đã lưu và khởi động lại dịch vụ FTP.";
    }
}

public sealed class MsSqlConfigurator(MsSqlSettings settings, ICommandRunner run) : IServiceConfigurator
{
    private static readonly (SettingDef Def, string Name, string Default)[] Items =
    [
        (new("maxServerMemory", "Bộ nhớ tối đa (MB)", SettingKinds.Int, "2147483647", "Nên chừa RAM cho hệ điều hành và IIS", 128, 2147483647), "max server memory (MB)", "2147483647"),
        (new("minServerMemory", "Bộ nhớ tối thiểu (MB)", SettingKinds.Int, "0", null, 0, 2147483647), "min server memory (MB)", "0"),
        (new("maxDop", "Max degree of parallelism", SettingKinds.Int, "0", "0 = dùng mọi CPU", 0, 32767), "max degree of parallelism", "0"),
        (new("costThreshold", "Cost threshold for parallelism", SettingKinds.Int, "5", null, 0, 32767), "cost threshold for parallelism", "5"),
        (new("optimizeAdHoc", "Optimize for ad hoc workloads", SettingKinds.Bool, "off"), "optimize for ad hoc workloads", "0"),
        (new("userConnections", "Số kết nối tối đa", SettingKinds.Int, "0", "0 = không giới hạn; cần khởi động lại SQL Server", 0, 32767, Restart: true), "user connections", "0"),
    ];

    public string Id => "mssql";
    public string Title => "SQL Server";
    public IReadOnlyList<SettingDef> Definitions { get; } = Items.Select(i => i.Def).ToArray();

    private Task<CommandResult> Sql(string sql, CancellationToken ct) =>
        run.RunCheckedAsync(settings.Sqlcmd, ["-S", settings.Server, "-E", "-b", "-h", "-1", "-W"], "SET NOCOUNT ON;\n" + sql + "\nGO\n", ct);

    public async Task<ConfigGroup> ReadAsync(CancellationToken ct)
    {
        var names = string.Join(",", Items.Select(i => $"N'{i.Name}'"));
        var r = await Sql($"SELECT name + N'|' + CONVERT(nvarchar(30), value_in_use) FROM sys.configurations WHERE name IN ({names});", ct);
        var live = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split('|')).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        var values = Items.Select(i =>
        {
            var v = live.GetValueOrDefault(i.Name);
            if (v is not null && i.Def.Kind == SettingKinds.Bool) v = v == "1" ? "on" : "off";
            return i.Def.With(v);
        }).ToArray();
        return new ConfigGroup(Id, Title, "mssql", values, $"sp_configure + RECONFIGURE trên {settings.Server}; \"Số kết nối tối đa\" cần khởi động lại SQL Server.");
    }

    public async Task<string> ApplyAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var lines = new List<string> { "EXEC sp_configure N'show advanced options', 1; RECONFIGURE;" };
        var restart = false;
        foreach (var (def, name, dflt) in Items)
        {
            if (!values.TryGetValue(def.Key, out var v)) continue;
            var value = v.Length == 0 ? dflt : def.Kind == SettingKinds.Bool ? (v == "on" ? "1" : "0") : v;
            lines.Add($"EXEC sp_configure N'{name}', {long.Parse(value)};");
            restart |= def.Restart;
        }
        if (lines.Count == 1) return "SQL Server: không có thay đổi.";
        lines.Add("RECONFIGURE WITH OVERRIDE;");
        await Sql(string.Join('\n', lines), ct);
        if (!restart) return "SQL Server: đã áp dụng (RECONFIGURE).";
        if (ServiceName(settings.Server) is not { } svc) return "SQL Server: đã lưu; cần khởi động lại SQL Server để áp dụng số kết nối tối đa.";
        await run.RunAsync("net", ["stop", svc, "/y"], ct: ct);
        await run.RunCheckedAsync("net", ["start", svc], ct: ct);
        return $"SQL Server: đã áp dụng và khởi động lại dịch vụ {svc}.";
    }

    /// <summary>Windows service of a local instance: ".\SQLEXPRESS" → MSSQL$SQLEXPRESS, "localhost" → MSSQLSERVER; null for remote/LocalDB.</summary>
    internal static string? ServiceName(string server)
    {
        var parts = server.Split('\\', 2);
        var host = parts[0].ToLowerInvariant();
        if (host is not ("." or "localhost" or "(local)" or "127.0.0.1") && !host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)) return null;
        if (parts.Length == 1) return "MSSQLSERVER";
        return System.Text.RegularExpressions.Regex.IsMatch(parts[1], "^[A-Za-z0-9_]{1,16}$") ? $"MSSQL${parts[1].ToUpperInvariant()}" : null;
    }
}
