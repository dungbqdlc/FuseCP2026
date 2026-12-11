using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting.WindowsServices;
using OpenHost.Contracts;
using OpenHost.Contracts.Payloads;
using OpenHost.Providers;

namespace OpenHost.Agent;

/// <summary>
/// Self-update: download the panel's agent binary, check its SHA-256 and that it runs, swap it in next to the
/// running one (kept as .old), then hand over to a watchdog that lives outside the agent's process tree. The
/// watchdog restarts the service and waits for the new agent to confirm it reached the panel; without that
/// confirmation it puts the old binary back and restarts again.
/// </summary>
public sealed class AgentUpdateHandler(string dataDir, Func<string, CancellationToken, Task<byte[]>> download,
    Func<AgentUpdatePlan, string?>? launchWatchdog = null, string? exePath = null) : IJobHandler
{
    public string JobType => JobTypes.AgentUpdate;

    public static readonly TimeSpan ConfirmTimeout = TimeSpan.FromMinutes(2);

    public async Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        var p = PayloadJson.Deserialize<AgentUpdate>(payload);
        if (!AgentVersions.IsOlder(AgentInfo.Version, p.Version))
            return JobOutcome.Ok(new { updated = false, version = AgentInfo.Version, message = "Agent đã ở phiên bản mới nhất." });

        var file = AgentUpdater.FileName();
        if (file is null) return JobOutcome.Fail($"No agent build for {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}.");
        if (!p.Files.TryGetValue(file, out var sha) || sha.Length != 64) return JobOutcome.Fail($"The panel has no {file}.");

        var exe = exePath ?? Environment.ProcessPath ?? throw new InvalidOperationException("Unknown agent path.");
        var plan = AgentUpdater.Plan(exe, dataDir, AgentInfo.Version, p.Version);
        if (File.Exists(plan.Pending)) return JobOutcome.Fail("An update is already in progress.");

        var bytes = await download(file, ct);
        var actual = Convert.ToHexString(SHA256.HashData(bytes));
        if (!actual.Equals(sha, StringComparison.OrdinalIgnoreCase))
            return JobOutcome.Fail($"Checksum mismatch for {file}: expected {sha}, got {actual}.");

        await File.WriteAllBytesAsync(plan.New, bytes, ct);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(plan.New, (UnixFileMode)0b111_101_101);
        var reported = await AgentUpdater.VersionOfAsync(plan.New, ct);
        if (reported != p.Version)
        {
            File.Delete(plan.New);
            return JobOutcome.Fail($"The downloaded agent reports version '{reported}', expected {p.Version}.");
        }

        // Renaming a running executable works on Linux and on NTFS; overwriting it does not on Windows.
        File.Move(exe, plan.Old, overwrite: true);
        File.Move(plan.New, exe);
        File.Delete(plan.Confirmed);
        await File.WriteAllTextAsync(plan.Pending, JsonSerializer.Serialize(new { from = plan.From, to = plan.To, at = DateTimeOffset.UtcNow }), ct);

        var how = (launchWatchdog ?? AgentUpdater.LaunchWatchdog)(plan);
        if (how is null)
        {
            // No service manager to restart us: undo, the binary must be replaced by hand.
            File.Move(exe, plan.New, overwrite: true);
            File.Move(plan.Old, exe);
            File.Delete(plan.New);
            File.Delete(plan.Pending);
            return JobOutcome.Fail("The agent runs in a console, not as a service: update it by hand.");
        }
        return JobOutcome.Ok(new
        {
            updated = true, from = plan.From, to = plan.To, restart = how,
            message = $"Đang cập nhật agent {plan.From} → {plan.To}; agent khởi động lại và tự quay về bản cũ nếu không kết nối lại được trong {ConfirmTimeout.TotalMinutes:0} phút.",
        });
    }
}

/// <param name="Pending">Exists while an update waits for confirmation.</param>
/// <param name="Confirmed">Written by the new agent once it is connected to the panel.</param>
public sealed record AgentUpdatePlan(string Exe, string New, string Old, string Pending, string Confirmed, string From, string To);

public static class AgentUpdater
{
    public const string ServiceLinux = "openhost-agent.service";
    public const string ServiceWindows = "OpenHostAgent";

    public static AgentUpdatePlan Plan(string exe, string dataDir, string from, string to) =>
        new(exe, exe + ".new", exe + ".old", Path.Combine(dataDir, "update-pending.json"), Path.Combine(dataDir, "update-ok"), from, to);

    /// <summary>Name of the binary built for this machine, as served under /downloads.</summary>
    public static string? FileName() => (OperatingSystem.IsWindows(), RuntimeInformation.OSArchitecture) switch
    {
        (false, Architecture.X64) when OperatingSystem.IsLinux() => "openhost-agent-linux-x64",
        (false, Architecture.Arm64) when OperatingSystem.IsLinux() => "openhost-agent-linux-arm64",
        (true, Architecture.X64) => "openhost-agent-win-x64.exe",
        _ => null,
    };

    public static async Task<string> VersionOfAsync(string exe, CancellationToken ct)
    {
        using var proc = Process.Start(new ProcessStartInfo(exe, ["version"]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var output = await proc.StandardOutput.ReadToEndAsync(timeout.Token);
        await proc.WaitForExitAsync(timeout.Token);
        return output.Trim();
    }

    /// <summary>Fetches /downloads/&lt;file&gt; from the panel over the agent's own TLS settings (client certificate, trust).</summary>
    public static async Task<byte[]> DownloadAsync(string dataDir, string file, CancellationToken ct)
    {
        var state = AgentState.Load(dataDir) ?? throw new InvalidOperationException("Agent is not enrolled.");
        using var cert = AgentState.LoadClientCertificate(dataDir);
        using var http = new HttpClient(AgentConnection.CreateHandler(state, cert)) { Timeout = TimeSpan.FromMinutes(10) };
        using var res = await http.GetAsync($"{state.PanelUrl.TrimEnd('/')}/downloads/{Uri.EscapeDataString(file)}", HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        if (res.Content.Headers.ContentLength > 512L * 1024 * 1024) throw new InvalidOperationException("Agent download is too large.");
        return await res.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>Called by the new agent once the panel welcomed it: the watchdog then keeps the new binary.</summary>
    public static void ConfirmIfPending(string dataDir)
    {
        var pending = Path.Combine(dataDir, "update-pending.json");
        if (!File.Exists(pending)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(pending));
            if (doc.RootElement.GetProperty("to").GetString() == AgentInfo.Version)
                File.WriteAllText(Path.Combine(dataDir, "update-ok"), AgentInfo.Version);
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException) { }
    }

    /// <returns>"systemd" / "service", or null when the agent is not running under a service manager.</returns>
    public static string? LaunchWatchdog(AgentUpdatePlan plan)
    {
        var seconds = (int)AgentUpdateHandler.ConfirmTimeout.TotalSeconds;
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("INVOCATION_ID") is not null)
        {
            // A transient unit runs outside the agent's cgroup, so restarting the agent does not kill it.
            var unit = $"openhost-agent-update-{DateTime.UtcNow:yyyyMMddHHmmss}";
            Process.Start(new ProcessStartInfo("systemd-run", ["--unit", unit, "--collect", "--quiet", "/bin/sh", "-c",
                LinuxScript(plan, $"systemctl restart {ServiceLinux}", seconds)]) { UseShellExecute = false })!.WaitForExit(10_000);
            return "systemd";
        }
        if (OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService())
        {
            // Child processes survive the service stopping (same as AgentRestarter).
            Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(WindowsScript(plan,
                    $"Stop-Service {ServiceWindows} -Force", $"Start-Service {ServiceWindows}", seconds)))])
            { UseShellExecute = false, CreateNoWindow = true });
            return "service";
        }
        return null;
    }

    private static string Sh(string s) => "'" + s.Replace("'", "'\\''") + "'";
    private static string Ps(string s) => "'" + s.Replace("'", "''") + "'";

    /// <summary>Restart, wait for the confirmation file, keep or roll back. <paramref name="restart"/> is a shell command.</summary>
    public static string LinuxScript(AgentUpdatePlan p, string restart, int seconds) => $"""
        sleep 3
        {restart}
        i=0
        while [ $i -lt {seconds} ] && [ ! -f {Sh(p.Confirmed)} ]; do sleep 1; i=$((i+1)); done
        if [ -f {Sh(p.Confirmed)} ]; then
          rm -f {Sh(p.Old)} {Sh(p.Pending)} {Sh(p.Confirmed)}
          echo "openhost agent updated to {p.To}"
        else
          mv -f {Sh(p.Old)} {Sh(p.Exe)}
          rm -f {Sh(p.Pending)}
          {restart}
          echo "openhost agent {p.To} did not reconnect; rolled back to {p.From}" >&2
        fi
        """;

    /// <summary>Same as <see cref="LinuxScript"/> for PowerShell; <paramref name="stop"/>/<paramref name="start"/> are PowerShell commands.</summary>
    public static string WindowsScript(AgentUpdatePlan p, string stop, string start, int seconds) => $$"""
        $ErrorActionPreference = 'Continue'
        Start-Sleep 3
        {{stop}}
        {{start}}
        $ok = $false
        for ($i = 0; $i -lt {{seconds}}; $i++) { if (Test-Path -LiteralPath {{Ps(p.Confirmed)}}) { $ok = $true; break }; Start-Sleep 1 }
        if ($ok) {
          Remove-Item -LiteralPath {{Ps(p.Old)}}, {{Ps(p.Pending)}}, {{Ps(p.Confirmed)}} -Force -ErrorAction SilentlyContinue
        } else {
          {{stop}}
          for ($i = 0; $i -lt 30; $i++) {
            try { Move-Item -LiteralPath {{Ps(p.Old)}} -Destination {{Ps(p.Exe)}} -Force -ErrorAction Stop; break } catch { Start-Sleep 1 }
          }
          Remove-Item -LiteralPath {{Ps(p.Pending)}} -Force -ErrorAction SilentlyContinue
          {{start}}
        }
        """;
}
