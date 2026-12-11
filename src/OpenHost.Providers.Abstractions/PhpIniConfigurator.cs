namespace OpenHost.Providers;

/// <summary>
/// php.ini of one PHP version (PHP-FPM on Linux, php-cgi under IIS). <paramref name="test"/> checks the new file
/// (rolled back on failure), <paramref name="reload"/> makes PHP pick it up. <paramref name="template"/> seeds a
/// missing php.ini (Windows ships only php.ini-production).
/// </summary>
public sealed class PhpIniConfigurator(string version, string iniPath, Func<CancellationToken, Task<CommandResult>>? test,
    Func<CancellationToken, Task>? reload, string applyNote, string? template = null) : IServiceConfigurator
{
    public static readonly SettingDef[] Defs =
    [
        new("memory_limit", "Giới hạn bộ nhớ", SettingKinds.Size, "128M", "-1 không được hỗ trợ ở đây", 1024 * 1024, int.MaxValue * 8L),
        new("upload_max_filesize", "Dung lượng tệp upload tối đa", SettingKinds.Size, "2M", null, 1024, int.MaxValue * 8L),
        new("post_max_size", "Dung lượng POST tối đa", SettingKinds.Size, "8M", "Nên lớn hơn dung lượng upload", 1024, int.MaxValue * 8L),
        new("max_execution_time", "Thời gian chạy tối đa (giây)", SettingKinds.Int, "30", null, 0, 86400),
        new("max_input_time", "Thời gian nhận dữ liệu (giây)", SettingKinds.Int, "60", null, 0, 86400),
        new("max_input_vars", "Số biến đầu vào tối đa", SettingKinds.Int, "1000", null, 100, 1000000),
        new("max_file_uploads", "Số tệp upload mỗi lần", SettingKinds.Int, "20", null, 1, 10000),
        new("display_errors", "Hiện lỗi PHP", SettingKinds.Bool, "off", "Chỉ bật khi gỡ lỗi"),
        new("date.timezone", "Múi giờ", SettingKinds.Text, "UTC", "Ví dụ Asia/Ho_Chi_Minh"),
        new("opcache.enable", "OPcache", SettingKinds.Bool, "on"),
        new("opcache.memory_consumption", "Bộ nhớ OPcache (MB)", SettingKinds.Int, "128", null, 8, 65536),
    ];

    public string Id => $"php-{version}";
    public string Title => $"PHP {version}";
    public IReadOnlyList<SettingDef> Definitions => Defs;

    public Task<ConfigGroup> ReadAsync(CancellationToken ct) =>
        Task.FromResult(new ConfigGroup(Id, Title, "php", ReadValues(FileUtil.ReadOrNull(iniPath) ?? (template is null ? "" : FileUtil.ReadOrNull(template) ?? "")), applyNote));

    public static ConfigSetting[] ReadValues(string ini) =>
        Defs.Select(d => d.With(IniFile.Get(ini, d.Key) is { } v ? Normalize(d, v) : null)).ToArray();

    public async Task<string> ApplyAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var existing = FileUtil.ReadOrNull(iniPath);
        var before = existing ?? (template is null ? "" : FileUtil.ReadOrNull(template) ?? "");
        var text = Update(before, values);
        if (text == before && existing is not null) return $"PHP {version}: không có thay đổi.";
        await FileUtil.WriteAtomicAsync(iniPath, text, ct);
        if (test is not null)
        {
            var r = await test(ct);
            if (!r.Ok)
            {
                FileUtil.Restore(iniPath, existing);
                throw new InvalidOperationException($"PHP {version} báo lỗi cấu hình, đã khôi phục: " + (r.StdErr + r.StdOut).Trim());
            }
        }
        if (reload is not null) await reload(ct);
        return $"PHP {version}: đã lưu php.ini" + (reload is not null ? " và tải lại." : ".");
    }

    public static string Update(string ini, IReadOnlyDictionary<string, string> values)
    {
        foreach (var d in Defs)
            if (values.TryGetValue(d.Key, out var v)) ini = IniFile.Set(ini, d.Key, ToIni(d, v));
        return ini;
    }

    private static string Normalize(SettingDef d, string v) => d.Kind switch
    {
        SettingKinds.Bool => v.ToLowerInvariant() is "1" or "on" or "true" or "yes" ? "on" : "off",
        SettingKinds.Size => v.ToUpperInvariant(),
        _ => v,
    };

    private static string ToIni(SettingDef d, string v) => v.Length == 0 ? "" : d.Kind switch
    {
        SettingKinds.Bool when d.Key.StartsWith("opcache.", StringComparison.Ordinal) => v == "on" ? "1" : "0",
        SettingKinds.Bool => v == "on" ? "On" : "Off",
        SettingKinds.Text => $"\"{v}\"",
        _ => v,
    };
}

