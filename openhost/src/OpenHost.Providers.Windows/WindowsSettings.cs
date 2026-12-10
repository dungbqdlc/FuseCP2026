namespace OpenHost.Providers.Windows;

/// <summary>providers.json on a Windows server. Every service is opt-in through its Enabled flag.</summary>
public sealed class WindowsSettings
{
    public WinOsSettings Os { get; set; } = new();
    public IisSettings Iis { get; set; } = new();
    public MsSqlSettings MsSql { get; set; } = new();
    public IisFtpSettings IisFtp { get; set; } = new();
}

public sealed class WinOsSettings
{
    public string HostingRoot { get; set; } = @"C:\inetpub\openhost";
    /// <summary>PowerShell reads the script from stdin ("-Command -"), so secrets never show on a command line.</summary>
    public string PowerShell { get; set; } = "powershell.exe";
    public string[] PowerShellArgs { get; set; } = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", "-"];
    public string Icacls { get; set; } = "icacls.exe";
}

public sealed class IisSettings
{
    public bool Enabled { get; set; }
    public string AppCmd { get; set; } = @"C:\Windows\System32\inetsrv\appcmd.exe";
    /// <summary>PHP version → php-cgi.exe, e.g. { "8.3": "C:\\PHP\\8.3\\php-cgi.exe" }. Empty: static/ASP.NET only.</summary>
    public Dictionary<string, string> PhpVersions { get; set; } = new();
    /// <summary>"" (No Managed Code: static, PHP, ASP.NET Core) or "v4.0" for classic ASP.NET.</summary>
    public string ManagedRuntimeVersion { get; set; } = "";
}

public sealed class MsSqlSettings
{
    public bool Enabled { get; set; }
    public string Sqlcmd { get; set; } = "sqlcmd";
    /// <summary>Instance, e.g. "localhost" or ".\\SQLEXPRESS". The agent's service account must be sysadmin (Windows auth).</summary>
    public string Server { get; set; } = "localhost";
}

public sealed class IisFtpSettings
{
    public bool Enabled { get; set; }
    public string SiteName { get; set; } = "OpenHost FTP";
    public int Port { get; set; } = 21;
    /// <summary>Root of the FTP site; each account is a virtual directory LocalUser\&lt;name&gt; pointing into its package.</summary>
    public string Root { get; set; } = @"C:\inetpub\openhost-ftp";
}
