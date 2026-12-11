namespace OpenHost.Providers.Linux;

/// <summary>
/// Per-server provider configuration, read from providers.json in the agent's data directory.
/// A service whose section is missing or has Enabled=false is not offered to the panel.
/// Defaults match Ubuntu 24.04 / Debian 12 packages.
/// </summary>
public sealed class LinuxSettings
{
    public OsSettings Os { get; set; } = new();
    public NginxSettings Nginx { get; set; } = new();
    public CertbotSettings Certbot { get; set; } = new();
    public MariaDbSettings MariaDb { get; set; } = new();
    public PowerDnsSettings PowerDns { get; set; } = new();
    public PureFtpdSettings PureFtpd { get; set; } = new();
}

public sealed class OsSettings
{
    public string HostingRoot { get; set; } = "/var/www/openhost";
    /// <summary>Group the web server runs as; it gets read access to hosting directories.</summary>
    public string WebServerGroup { get; set; } = "www-data";
    public string NoLoginShell { get; set; } = "/usr/sbin/nologin";
}

public sealed class NginxSettings
{
    public bool Enabled { get; set; }
    public string ConfDir { get; set; } = "/etc/nginx/conf.d";
    /// <summary>Main config: server-wide settings (worker_connections, client_max_body_size...) are edited here.</summary>
    public string MainConfig { get; set; } = "/etc/nginx/nginx.conf";
    public string LogDir { get; set; } = "/var/log/nginx";
    /// <summary>Also listen on [::]. Turn off on hosts without IPv6.</summary>
    public bool ListenIPv6 { get; set; } = true;
    public string[] TestCommand { get; set; } = ["nginx", "-t"];
    public string[] ReloadCommand { get; set; } = ["systemctl", "reload", "nginx"];
    /// <summary>PHP versions installed with php-fpm, e.g. ["8.3"].</summary>
    public string[] PhpVersions { get; set; } = [];
    /// <summary>{v} is replaced by the PHP version.</summary>
    public string PhpPoolDir { get; set; } = "/etc/php/{v}/fpm/pool.d";
    /// <summary>php.ini of PHP-FPM, edited from the panel's service settings.</summary>
    public string PhpIniPath { get; set; } = "/etc/php/{v}/fpm/php.ini";
    public string PhpSocketDir { get; set; } = "/run/php";
    public string[] PhpTestCommand { get; set; } = ["php-fpm{v}", "-t"];
    public string[] PhpReloadCommand { get; set; } = ["systemctl", "reload", "php{v}-fpm"];
    public WafSettings Waf { get; set; } = new();
    public NginxUpgradeSettings Upgrade { get; set; } = new();
}

/// <summary>
/// ModSecurity v3 + OWASP Core Rule Set (Debian/Ubuntu: libnginx-mod-http-modsecurity modsecurity-crs).
/// Rules are loaded once at http level; each site only switches the engine on, in blocking or log-only mode.
/// </summary>
/// <summary>Upgrading nginx from the panel, through the OS package manager.</summary>
public sealed class NginxUpgradeSettings
{
    /// <summary>Lets the panel check for and install nginx package updates.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>"auto" (apt-get if present, else dnf), "apt" or "dnf".</summary>
    public string PackageManager { get; set; } = "auto";
    /// <summary>
    /// Run after a successful upgrade and config test so the new binary is used.
    /// Debian's package already hot-swaps the binary; a restart is the portable choice.
    /// </summary>
    public string[] RestartCommand { get; set; } = ["systemctl", "restart", "nginx"];
    public string[] VersionCommand { get; set; } = ["nginx", "-v"];
}

public sealed class WafSettings
{
    public bool Enabled { get; set; }
    /// <summary>Base ModSecurity config shipped with the module (request body limits, audit log...).</summary>
    public string ModSecurityConfig { get; set; } = "/etc/nginx/modsecurity.conf";
    /// <summary>
    /// OWASP CRS files, in load order. libmodsecurity v3 has no IncludeOptional, so a plain path
    /// that does not exist is skipped; a path with a wildcard is always included.
    /// Defaults match the Debian/Ubuntu modsecurity-crs package.
    /// </summary>
    public string[] CrsIncludes { get; set; } =
    [
        "/etc/modsecurity/crs/crs-setup.conf",
        "/etc/modsecurity/crs/REQUEST-900-EXCLUSION-RULES-BEFORE-CRS.conf",
        "/usr/share/modsecurity-crs/rules/*.conf",
        "/etc/modsecurity/crs/RESPONSE-999-EXCLUSION-RULES-AFTER-CRS.conf",
    ];
    /// <summary>Rules file OpenHost writes (base config + engine on + CRS).</summary>
    public string RulesFile { get; set; } = "/etc/nginx/openhost-waf.conf";
}

public sealed class CertbotSettings
{
    public bool Enabled { get; set; }
    public string Certbot { get; set; } = "certbot";
    public string? Email { get; set; }
    public string LiveDir { get; set; } = "/etc/letsencrypt/live";
    /// <summary>Use Let's Encrypt staging (untrusted certificates, high rate limits) for testing.</summary>
    public bool Staging { get; set; }
}

public sealed class MariaDbSettings
{
    public bool Enabled { get; set; }
    /// <summary>Client run as root; on Debian/Ubuntu root logs in through the unix socket without a password.</summary>
    public string Client { get; set; } = "mariadb";
    public string[] ClientArgs { get; set; } = ["--batch", "--skip-column-names"];
    /// <summary>Host part of created accounts: "localhost" for sites on the same server, "%" for remote access.</summary>
    public string UserHost { get; set; } = "localhost";
    /// <summary>Server tuning written from the panel ([mysqld] section). Loaded after the distribution's files.</summary>
    public string TuningFile { get; set; } = "/etc/mysql/mariadb.conf.d/70-openhost-tuning.cnf";
    public string[] RestartCommand { get; set; } = ["systemctl", "restart", "mariadb"];
}

public sealed class PowerDnsSettings
{
    public bool Enabled { get; set; }
    public string ApiUrl { get; set; } = "http://127.0.0.1:8081";
    public string ApiKey { get; set; } = "";
    public string ServerId { get; set; } = "localhost";
    /// <summary>NS records for new zones, e.g. ["ns1.example.vn.", "ns2.example.vn."].</summary>
    public string[] Nameservers { get; set; } = [];
    /// <summary>SOA contact, e.g. "hostmaster@example.vn". Empty means hostmaster.&lt;zone&gt;.</summary>
    public string Hostmaster { get; set; } = "";
}

public sealed class PureFtpdSettings
{
    public bool Enabled { get; set; }
    public string PurePw { get; set; } = "pure-pw";
    public string PasswdFile { get; set; } = "/etc/pure-ftpd/pureftpd.passwd";
    public string DbFile { get; set; } = "/etc/pure-ftpd/pureftpd.pdb";
    /// <summary>Debian layout: one file per option, named after it (e.g. PassivePortRange).</summary>
    public string ConfDir { get; set; } = "/etc/pure-ftpd/conf";
    public string[] RestartCommand { get; set; } = ["systemctl", "restart", "pure-ftpd"];
}
