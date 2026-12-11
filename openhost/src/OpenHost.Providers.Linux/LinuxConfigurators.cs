using System.Text;

namespace OpenHost.Providers.Linux;

// Server-wide settings of the Linux services, changed from the panel's "service settings" tab.
// Each Apply backs up the file, writes it, tests the service's config and reloads or restarts it;
// if the test or restart fails the previous file is put back.

internal static class Cmd
{
    public static Task<CommandResult> Run(ICommandRunner run, string[] command, CancellationToken ct) =>
        run.RunCheckedAsync(command[0], command.Skip(1).ToArray(), null, ct);
}

public sealed class NginxConfigurator(NginxSettings settings, ICommandRunner run) : IServiceConfigurator
{
    private static readonly (SettingDef Def, string Block)[] Items =
    [
        (new("worker_processes", "Số tiến trình worker", SettingKinds.AutoInt, "1", "auto = bằng số CPU", 1, 256), NginxConf.Main),
        (new("worker_connections", "Kết nối mỗi worker", SettingKinds.Int, "512", null, 64, 65535), NginxConf.Events),
        (new("client_max_body_size", "Dung lượng upload tối đa", SettingKinds.Size, "1M", "Ví dụ 64M, 1G", 0, int.MaxValue), NginxConf.Http),
        (new("keepalive_timeout", "Keep-alive (giây)", SettingKinds.Int, "75", null, 0, 3600), NginxConf.Http),
        (new("client_body_timeout", "Thời gian chờ gửi dữ liệu (giây)", SettingKinds.Int, "60", null, 1, 3600), NginxConf.Http),
        (new("send_timeout", "Thời gian chờ trả dữ liệu (giây)", SettingKinds.Int, "60", null, 1, 3600), NginxConf.Http),
        (new("fastcgi_read_timeout", "Thời gian chờ PHP (giây)", SettingKinds.Int, "60", "Tăng khi script chạy lâu", 1, 86400), NginxConf.Http),
        (new("gzip", "Nén gzip", SettingKinds.Bool, "off"), NginxConf.Http),
        (new("server_tokens", "Hiện phiên bản nginx", SettingKinds.Bool, "on", "Nên tắt"), NginxConf.Http),
    ];

    public string Id => "nginx";
    public string Title => "Nginx";
    public IReadOnlyList<SettingDef> Definitions { get; } = Items.Select(i => i.Def).ToArray();

    public Task<ConfigGroup> ReadAsync(CancellationToken ct)
    {
        var text = File.ReadAllText(settings.MainConfig);
        var values = Items.Select(i => i.Def.With(Display(i.Def, NginxConf.Get(text, i.Block, i.Def.Key)))).ToArray();
        return Task.FromResult(new ConfigGroup(Id, Title, "nginx", values, $"Sửa {settings.MainConfig}, chạy nginx -t rồi reload nginx."));
    }

    public async Task<string> ApplyAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var before = await File.ReadAllTextAsync(settings.MainConfig, ct);
        var text = before;
        foreach (var (def, block) in Items)
            if (values.TryGetValue(def.Key, out var v)) text = NginxConf.Set(text, block, def.Key, ToNginx(def, v));
        if (text == before) return "nginx: không có thay đổi.";
        await FileUtil.WriteAtomicAsync(settings.MainConfig, text, ct);
        var test = await run.RunAsync(settings.TestCommand[0], settings.TestCommand.Skip(1).ToArray(), null, ct);
        if (!test.Ok)
        {
            await FileUtil.WriteAtomicAsync(settings.MainConfig, before, ct);
            throw new InvalidOperationException("nginx -t báo lỗi, đã khôi phục cấu hình cũ: " + (test.StdErr + test.StdOut).Trim());
        }
        // worker_processes/worker_connections take effect on reload too (new workers).
        await Cmd.Run(run, settings.ReloadCommand, ct);
        return "nginx: đã lưu, nginx -t đạt, đã reload.";
    }

    private static string? Display(SettingDef d, string? v) =>
        v is null ? null : d.Kind == SettingKinds.Size ? v.ToUpperInvariant() : v;

    private static string ToNginx(SettingDef d, string v) => d.Kind == SettingKinds.Size ? v.ToLowerInvariant() : v;
}

/// <summary>Pure-FTPd (Debian layout: /etc/pure-ftpd/conf/&lt;Option&gt; files).</summary>
public sealed class PureFtpdConfigurator(PureFtpdSettings settings, ICommandRunner run) : IServiceConfigurator
{
    private static readonly SettingDef[] Defs =
    [
        new("PassivePortRange", "Dải cổng FTP thụ động", SettingKinds.PortRange, null, "Ví dụ 30000-30100; mở dải này trên tường lửa"),
        new("ForcePassiveIP", "IP công khai cho chế độ thụ động", SettingKinds.Text, null, "Chỉ cần khi máy ở sau NAT"),
        new("MaxClientsNumber", "Số kết nối tối đa", SettingKinds.Int, "50", null, 1, 10000),
        new("MaxClientsPerIP", "Kết nối tối đa mỗi IP", SettingKinds.Int, null, null, 1, 1000),
        new("MaxIdleTime", "Ngắt khi không hoạt động (phút)", SettingKinds.Int, "15", null, 1, 1440),
    ];

    public string Id => "ftp";
    public string Title => "FTP (Pure-FTPd)";
    public IReadOnlyList<SettingDef> Definitions => Defs;

    private string PathOf(string key) => Path.Combine(settings.ConfDir, key);

    public Task<ConfigGroup> ReadAsync(CancellationToken ct)
    {
        var values = Defs.Select(d =>
        {
            var raw = FileUtil.ReadOrNull(PathOf(d.Key))?.Trim();
            if (string.IsNullOrEmpty(raw)) return d.With(null);
            return d.With(d.Kind == SettingKinds.PortRange ? raw.Replace(' ', '-') : raw);
        }).ToArray();
        return Task.FromResult(new ConfigGroup(Id, Title, "ftp", values, $"Ghi các tệp trong {settings.ConfDir} rồi khởi động lại Pure-FTPd."));
    }

    public async Task<string> ApplyAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var backup = new Dictionary<string, string?>();
        var changed = false;
        foreach (var d in Defs)
        {
            if (!values.TryGetValue(d.Key, out var v)) continue;
            var path = PathOf(d.Key);
            var before = FileUtil.ReadOrNull(path);
            var content = v.Length == 0 ? null : (d.Kind == SettingKinds.PortRange ? v.Replace('-', ' ') : v) + "\n";
            if (before == content) continue;
            backup[path] = before;
            if (content is null) File.Delete(path);
            else await FileUtil.WriteAtomicAsync(path, content, ct);
            changed = true;
        }
        if (!changed) return "FTP: không có thay đổi.";
        var restart = await run.RunAsync(settings.RestartCommand[0], settings.RestartCommand.Skip(1).ToArray(), null, ct);
        if (!restart.Ok)
        {
            foreach (var (path, before) in backup) FileUtil.Restore(path, before);
            await run.RunAsync(settings.RestartCommand[0], settings.RestartCommand.Skip(1).ToArray(), null, ct);
            throw new InvalidOperationException("Pure-FTPd không khởi động được, đã khôi phục: " + (restart.StdErr + restart.StdOut).Trim());
        }
        return "FTP: đã lưu và khởi động lại Pure-FTPd.";
    }
}

/// <summary>MariaDB server variables, written to an OpenHost tuning file and applied by restarting MariaDB.</summary>
public sealed class MariaDbConfigurator(MariaDbSettings settings, ICommandRunner run) : IServiceConfigurator
{
    private static readonly SettingDef[] Defs =
    [
        new("max_connections", "Số kết nối tối đa", SettingKinds.Int, "151", null, 10, 100000, Restart: true),
        new("innodb_buffer_pool_size", "InnoDB buffer pool", SettingKinds.Size, "128M", "Thường 50–70% RAM của máy CSDL riêng", 8 * 1024 * 1024, long.MaxValue, Restart: true),
        new("max_allowed_packet", "Gói tin tối đa", SettingKinds.Size, "16M", null, 1024, 1024L * 1024 * 1024, Restart: true),
        new("wait_timeout", "Đóng kết nối rảnh sau (giây)", SettingKinds.Int, "28800", null, 1, 31536000, Restart: true),
        new("tmp_table_size", "Bảng tạm trong RAM", SettingKinds.Size, "16M", null, 1024, long.MaxValue, Restart: true),
        new("max_heap_table_size", "Bảng MEMORY tối đa", SettingKinds.Size, "16M", null, 16384, long.MaxValue, Restart: true),
        new("slow_query_log", "Ghi log truy vấn chậm", SettingKinds.Bool, "off", null, Restart: true),
        new("long_query_time", "Ngưỡng truy vấn chậm (giây)", SettingKinds.Int, "10", null, 0, 3600, Restart: true),
        new("bind_address", "Địa chỉ lắng nghe", SettingKinds.Text, "127.0.0.1", "0.0.0.0 để máy web khác kết nối", Restart: true),
    ];

    public string Id => "mysql";
    public string Title => "MariaDB / MySQL";
    public IReadOnlyList<SettingDef> Definitions => Defs;

    public async Task<ConfigGroup> ReadAsync(CancellationToken ct)
    {
        var names = string.Join(",", Defs.Select(d => $"'{d.Key}'"));
        var r = await run.RunCheckedAsync(settings.Client, settings.ClientArgs, $"SHOW GLOBAL VARIABLES WHERE Variable_name IN ({names});", ct);
        var live = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('\t')).Where(p => p.Length >= 2).ToDictionary(p => p[0].Trim(), p => p[1].Trim());
        var values = Defs.Select(d => d.With(live.TryGetValue(d.Key, out var v) ? Display(d, v) : null)).ToArray();
        return new ConfigGroup(Id, Title, "mysql", values, $"Ghi {settings.TuningFile} rồi khởi động lại MariaDB (các kết nối đang mở bị ngắt).");
    }

    private static string Display(SettingDef d, string v) => d.Kind switch
    {
        SettingKinds.Size when long.TryParse(v, out var b) => ConfigValues.FromBytes(b),
        SettingKinds.Bool => v.Equals("ON", StringComparison.OrdinalIgnoreCase) || v == "1" ? "on" : "off",
        SettingKinds.Int when v.Contains('.') => v.Split('.')[0], // long_query_time = 10.000000
        _ => v,
    };

    public async Task<string> ApplyAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var before = FileUtil.ReadOrNull(settings.TuningFile);
        var text = Update(before, values);
        if (text == (before ?? "")) return "MariaDB: không có thay đổi.";
        await FileUtil.WriteAtomicAsync(settings.TuningFile, text, ct);
        var restart = await run.RunAsync(settings.RestartCommand[0], settings.RestartCommand.Skip(1).ToArray(), null, ct);
        if (!restart.Ok)
        {
            FileUtil.Restore(settings.TuningFile, before);
            await run.RunAsync(settings.RestartCommand[0], settings.RestartCommand.Skip(1).ToArray(), null, ct);
            throw new InvalidOperationException("MariaDB không khởi động được với cấu hình mới, đã khôi phục: " + (restart.StdErr + restart.StdOut).Trim());
        }
        return "MariaDB: đã lưu và khởi động lại.";
    }

    internal static string Update(string? file, IReadOnlyDictionary<string, string> values)
    {
        var text = file ?? "# Written by OpenHost (panel > Servers > service settings).\n[mysqld]\n";
        foreach (var d in Defs)
            if (values.TryGetValue(d.Key, out var v))
                text = IniFile.Set(text, d.Key, d.Kind == SettingKinds.Bool && v.Length > 0 ? (v == "on" ? "1" : "0") : v);
        return text;
    }
}
