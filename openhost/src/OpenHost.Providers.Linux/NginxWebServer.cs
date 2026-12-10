using System.Text;
using OpenHost.Contracts;

namespace OpenHost.Providers.Linux;

/// <summary>
/// One nginx server block and (for PHP sites) one php-fpm pool per site, both named openhost-SITEID.
/// Every change is checked with `nginx -t` / `php-fpm -t` and rolled back if the check fails,
/// so one bad site can never take the web server down for everyone else.
/// </summary>
public sealed class NginxWebServer(NginxSettings settings, OsSettings os, ICommandRunner run) : IWebServer
{
    public string Kind => "nginx";

    public string DocumentRootFor(string systemUser, string primaryDomain)
    {
        Names.Require(Names.IsSystemUser(systemUser), "system user");
        Names.Require(Names.IsDomain(primaryDomain), "domain");
        return PosixPath.Combine(os.HostingRoot, systemUser, primaryDomain, "public_html");
    }

    internal string ConfPath(string siteId) => PosixPath.Combine(settings.ConfDir, $"openhost-{siteId}.conf");
    internal string PoolPath(string siteId, string v) => PosixPath.Combine(settings.PhpPoolDir.Replace("{v}", v), $"openhost-{siteId}.conf");
    internal string SocketPath(string siteId) => PosixPath.Combine(settings.PhpSocketDir, $"openhost-{siteId}.sock");

    public async Task ApplySiteAsync(WebSiteSpec site, CancellationToken ct)
    {
        Validate(site);
        if (site.PhpVersion is { } v && !settings.PhpVersions.Contains(v))
            throw new ArgumentException($"PHP {v} is not installed on this server. Available: {string.Join(", ", settings.PhpVersions)}");

        // 0. Upload limit is server-wide (nginx.conf http block, editable in the panel); give it a sane default.
        await EnsureHttpDefaultAsync("client_max_body_size", "64m", ct);

        // 1. PHP pool for the chosen version; remove pools of other versions (version switch).
        foreach (var other in settings.PhpVersions.Where(x => x != site.PhpVersion))
        {
            var stale = PoolPath(site.SiteId, other);
            if (File.Exists(stale))
            {
                File.Delete(stale);
                await RunPhp(settings.PhpReloadCommand, other, ct);
            }
        }
        if (site.PhpVersion is { } php)
        {
            var pool = PoolPath(site.SiteId, php);
            var before = FileUtil.ReadOrNull(pool);
            var content = RenderPool(site, SocketPath(site.SiteId), os.WebServerGroup);
            if (before != content)
            {
                await FileUtil.WriteAtomicAsync(pool, content, ct);
                try { await RunPhp(settings.PhpTestCommand, php, ct); }
                catch { FileUtil.Restore(pool, before); throw; }
                await RunPhp(settings.PhpReloadCommand, php, ct);
            }
        }

        // 2. WAF rules loaded at http level (once per server), if this site wants them.
        if (site.Waf != WafModes.Off) await EnsureWafAsync(ct);

        // 3. nginx server block.
        var conf = ConfPath(site.SiteId);
        var previous = FileUtil.ReadOrNull(conf);
        var rendered = RenderServerBlock(site, site.PhpVersion is null ? null : SocketPath(site.SiteId), settings.LogDir, settings.ListenIPv6);
        if (previous == rendered) return;
        await FileUtil.WriteAtomicAsync(conf, rendered, ct);
        try { await run.RunCheckedAsync(settings.TestCommand, ct); }
        catch { FileUtil.Restore(conf, previous); throw; }
        await run.RunCheckedAsync(settings.ReloadCommand, ct);
    }

    internal string WafHttpConf => PosixPath.Combine(settings.ConfDir, "00-openhost-waf.conf");

    internal string RenderWafRules()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("# Managed by OpenHost. ModSecurity base config + OWASP CRS, engine on (sites may switch to DetectionOnly).\n");
        sb.Append($"Include {settings.Waf.ModSecurityConfig}\n");
        sb.Append("SecRuleEngine On\n");
        foreach (var inc in settings.Waf.CrsIncludes)
            if (inc.Contains('*') || File.Exists(inc)) sb.Append($"Include {inc}\n");
        return sb.ToString();
    }

    /// <summary>Writes the shared rules file and loads it at http level; the module stays off until a site turns it on.</summary>
    internal async Task EnsureWafAsync(CancellationToken ct)
    {
        if (!settings.Waf.Enabled) throw new InvalidOperationException("The WAF is not enabled on this server.");
        var rules = settings.Waf.RulesFile;
        var http = WafHttpConf;
        var (oldRules, oldHttp) = (FileUtil.ReadOrNull(rules), FileUtil.ReadOrNull(http));
        var newRules = RenderWafRules();
        var newHttp = $"# Managed by OpenHost.\nmodsecurity_rules_file {rules};\n";
        if (oldRules == newRules && oldHttp == newHttp) return;
        await FileUtil.WriteAtomicAsync(rules, newRules, ct);
        await FileUtil.WriteAtomicAsync(http, newHttp, ct);
        try { await run.RunCheckedAsync(settings.TestCommand, ct); }
        catch { FileUtil.Restore(rules, oldRules); FileUtil.Restore(http, oldHttp); throw; }
        await run.RunCheckedAsync(settings.ReloadCommand, ct);
    }

    public async Task DeleteSiteAsync(string siteId, string systemUser, CancellationToken ct)
    {
        Names.Require(Names.IsSiteId(siteId), "site id");
        var conf = ConfPath(siteId);
        if (File.Exists(conf))
        {
            File.Delete(conf);
            await run.RunCheckedAsync(settings.ReloadCommand, ct);
        }
        foreach (var v in settings.PhpVersions)
        {
            var pool = PoolPath(siteId, v);
            if (!File.Exists(pool)) continue;
            File.Delete(pool);
            await RunPhp(settings.PhpReloadCommand, v, ct);
        }
    }

    private Task RunPhp(string[] template, string version, CancellationToken ct) =>
        run.RunCheckedAsync(template.Select(a => a.Replace("{v}", version)).ToArray(), ct);

    private static void Validate(WebSiteSpec s)
    {
        Names.Require(Names.IsSiteId(s.SiteId), "site id");
        Names.Require(Names.IsSystemUser(s.SystemUser), "system user");
        Names.Require(s.Domains.Count > 0 && s.Domains.All(Names.IsDomain), "domain");
        Names.Require(s.PhpVersion is null || Names.IsPhpVersion(s.PhpVersion), "PHP version");
        Names.Require(WafModes.IsValid(s.Waf), "WAF mode");
        Names.Require(!s.DocumentRoot.Contains("..") && s.DocumentRoot.StartsWith('/') && !s.DocumentRoot.Any(c => char.IsWhiteSpace(c) || c is ';' or '{' or '}' or '"' or '\''), "document root");
        if (s.TlsCertificatePath is not null || s.TlsKeyPath is not null)
            Names.Require(IsPlainPath(s.TlsCertificatePath) && IsPlainPath(s.TlsKeyPath), "certificate path");
    }

    private static bool IsPlainPath(string? p) => p is not null && p.StartsWith('/') && !p.Any(c => char.IsWhiteSpace(c) || c is ';' or '{' or '}' or '"' or '\'');

    /// <summary>The account's private temp/session folder (home/tmp, mode 0700): no shared /tmp between customers.</summary>
    private static string TmpOf(WebSiteSpec s) => PosixPath.Combine(PosixPath.Directory(PosixPath.Directory(s.DocumentRoot)!)!, "tmp");

    internal static string RenderPool(WebSiteSpec s, string socket, string webGroup) => $"""
        ; Managed by OpenHost. Manual changes are overwritten.
        [openhost-{s.SiteId}]
        user = {s.SystemUser}
        group = {s.SystemUser}
        listen = {socket}
        listen.owner = {s.SystemUser}
        listen.group = {webGroup}
        listen.mode = 0660
        pm = ondemand
        pm.max_children = 10
        pm.process_idle_timeout = 30s
        pm.max_requests = 500
        php_admin_value[open_basedir] = {PosixPath.Directory(s.DocumentRoot)}/:{TmpOf(s)}/
        php_admin_value[upload_tmp_dir] = {TmpOf(s)}
        php_admin_value[sys_temp_dir] = {TmpOf(s)}
        php_admin_value[session.save_path] = {TmpOf(s)}
        php_admin_value[session.gc_probability] = 1
        php_admin_value[disable_functions] = exec,passthru,shell_exec,system,proc_open,popen,pcntl_exec
        php_admin_flag[expose_php] = off

        """;

    /// <summary>Adds an http-level directive to nginx.conf when the admin has not set it (once per server).</summary>
    private async Task EnsureHttpDefaultAsync(string name, string value, CancellationToken ct)
    {
        if (!File.Exists(settings.MainConfig)) return;
        var text = await File.ReadAllTextAsync(settings.MainConfig, ct);
        if (NginxConf.Get(text, NginxConf.Http, name) is not null) return;
        try { await FileUtil.WriteAtomicAsync(settings.MainConfig, NginxConf.Set(text, NginxConf.Http, name, value), ct); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { /* custom or read-only nginx.conf: leave it alone */ }
    }

    internal static string RenderServerBlock(WebSiteSpec s, string? phpSocket, string logDir, bool ipv6 = true)
    {
        var names = string.Join(' ', s.Domains);
        // ModSecurity reports rule matches that did not block at "info"; in log-only mode raise the
        // site's error log to info so the would-be blocks are visible to the customer.
        var errLevel = s.Waf == WafModes.Detect ? " info" : "";
        var logs = $"""
                access_log {logDir}/openhost-{s.SiteId}.access.log;
                error_log {logDir}/openhost-{s.SiteId}.error.log{errLevel};
            """;
        var body = new StringBuilder();
        body.AppendLine($"    root {s.DocumentRoot};");
        body.AppendLine(phpSocket is null ? "    index index.html index.htm;" : "    index index.php index.html index.htm;");
        body.AppendLine(logs);
        if (s.Waf != WafModes.Off)
        {
            body.AppendLine("    modsecurity on;");
            if (s.Waf == WafModes.Detect) body.AppendLine("    modsecurity_rules 'SecRuleEngine DetectionOnly';");
        }
        body.AppendLine("    location ^~ /.well-known/acme-challenge/ { default_type text/plain; try_files $uri =404; }");
        body.AppendLine("    location ~ /\\.(?!well-known) { deny all; }");
        if (!s.Enabled)
        {
            body.AppendLine("    location / { return 403 \"This website is suspended.\"; }");
        }
        else if (phpSocket is null)
        {
            body.AppendLine("    location / { try_files $uri $uri/ =404; }");
        }
        else
        {
            body.AppendLine("    location / { try_files $uri $uri/ /index.php?$query_string; }");
            body.AppendLine("    location ~ \\.php$ {");
            body.AppendLine("        try_files $uri =404;");
            body.AppendLine("        include fastcgi_params;");
            body.AppendLine("        fastcgi_param SCRIPT_FILENAME $realpath_root$fastcgi_script_name;");
            body.AppendLine("        fastcgi_param DOCUMENT_ROOT $realpath_root;");
            body.AppendLine($"        fastcgi_pass unix:{phpSocket};");
            body.AppendLine("    }");
        }

        var sb = new StringBuilder();
        sb.AppendLine($"# Managed by OpenHost (site {s.SiteId}). Manual changes are overwritten.");
        var tls = s.TlsCertificatePath is not null && s.TlsKeyPath is not null;
        if (tls && s.ForceHttps)
        {
            sb.AppendLine("server {");
            sb.AppendLine("    listen 80;");
            if (ipv6) sb.AppendLine("    listen [::]:80;");
            sb.AppendLine($"    server_name {names};");
            sb.AppendLine("    location ^~ /.well-known/acme-challenge/ { root " + s.DocumentRoot + "; default_type text/plain; }");
            sb.AppendLine("    location / { return 301 https://$host$request_uri; }");
            sb.AppendLine("}");
        }
        sb.AppendLine("server {");
        if (!(tls && s.ForceHttps))
        {
            sb.AppendLine("    listen 80;");
            if (ipv6) sb.AppendLine("    listen [::]:80;");
        }
        if (tls)
        {
            // "listen ... http2" works on nginx 1.18+ (Ubuntu 24.04 ships 1.24, which lacks "http2 on").
            sb.AppendLine("    listen 443 ssl http2;");
            if (ipv6) sb.AppendLine("    listen [::]:443 ssl http2;");
            sb.AppendLine($"    ssl_certificate {s.TlsCertificatePath};");
            sb.AppendLine($"    ssl_certificate_key {s.TlsKeyPath};");
        }
        sb.AppendLine($"    server_name {names};");
        sb.Append(body);
        sb.AppendLine("}");
        return sb.ToString();
    }
}
