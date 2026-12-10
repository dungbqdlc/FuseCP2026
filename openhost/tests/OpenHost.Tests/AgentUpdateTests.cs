using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenHost.Agent;
using OpenHost.Contracts;
using OpenHost.Contracts.Payloads;
using OpenHost.Panel.Api;
using OpenHost.Panel.Data;
using OpenHost.Providers;

namespace OpenHost.Tests;

public class AgentUpdateTests : IClassFixture<PanelFactory>, IDisposable
{
    private readonly PanelFactory _f;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "openhost-upd-" + Guid.NewGuid().ToString("N"));
    public AgentUpdateTests(PanelFactory f) { _f = f; Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static JsonElement Payload(object p) => JsonDocument.Parse(PayloadJson.Serialize(p)).RootElement;
    private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    [Theory]
    [InlineData("0.1.0", "0.2.0", -1)]
    [InlineData("0.2.0-dev.202612101430", "0.2.0", -1)]
    [InlineData("0.2.0-dev.202612101430", "0.2.0-dev.202612101500", -1)]
    [InlineData("0.10.0", "0.9.9", 1)]
    [InlineData("1.0.0+abc", "1.0.0", 0)]
    [InlineData(null, "0.0.1", -1)]
    public void Versions_compare_numerically_with_prereleases_first(string? a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(AgentVersions.Compare(a, b)));

    [Fact]
    public async Task Panel_marks_old_agents_and_sends_the_update_job_with_checksums()
    {
        var downloads = Path.Combine(_f.DataDir, "downloads");
        Directory.CreateDirectory(downloads);
        var bin = Encoding.UTF8.GetBytes("fake agent");
        await File.WriteAllBytesAsync(Path.Combine(downloads, "openhost-agent-linux-x64"), bin);
        await File.WriteAllTextAsync(Path.Combine(downloads, "VERSION"), "9.9.9\n");

        var admin = await _f.LoginAsync();
        var updater = new RecordingHandler(JobTypes.AgentUpdate);
        await using var agent = await TestAgent.StartAsync(_f, admin, "upd-1", [updater]);
        await using var old = await TestAgent.StartAsync(_f, admin, "upd-old", []);

        var version = await admin.GetFromJsonAsync<JsonElement>("/api/system/version");
        Assert.Equal("9.9.9", version.GetProperty("agent").GetString());
        var servers = (await admin.GetFromJsonAsync<ServerDto[]>("/api/servers", Json.Options))!;
        Assert.True(servers.Single(s => s.Id == agent.ServerId).AgentOutdated);

        // An agent without the agent.update handler is told to re-install.
        var refused = await admin.PostAsync($"/api/servers/{old.ServerId}/agent-update", null);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var resp = await admin.PostAsync($"/api/servers/{agent.ServerId}/agent-update", null);
        Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
        var job = (await resp.Content.ReadFromJsonAsync<JobDto>(Json.Options))!;
        await Wait.ForAsync(async () => (await admin.GetFromJsonAsync<JobDto>($"/api/jobs/{job.Id}", Json.Options))!.Status == JobStatus.Succeeded ? "ok" : null);
        var sent = JsonSerializer.Deserialize<AgentUpdate>(updater.Payloads.Single(), PayloadJson.Options)!;
        Assert.Equal("9.9.9", sent.Version);
        Assert.Equal(Sha(bin), sent.Files["openhost-agent-linux-x64"]);
    }

    private (string Exe, AgentUpdateHandler Handler, List<AgentUpdatePlan> Launched) NewHandler(byte[] download, Func<AgentUpdatePlan, string?>? watchdog = null)
    {
        var exe = Path.Combine(_dir, "openhost-agent");
        File.WriteAllText(exe, "old binary");
        var launched = new List<AgentUpdatePlan>();
        var handler = new AgentUpdateHandler(_dir, (_, _) => Task.FromResult(download),
            p => { launched.Add(p); return watchdog is null ? "test" : watchdog(p); }, exe);
        return (exe, handler, launched);
    }

    // The new binary is run with "version" before it is swapped in: a shell script stands in for it.
    private static byte[] FakeAgent(string version) => Encoding.UTF8.GetBytes($"#!/bin/sh\necho {version}\n");
    private static Dictionary<string, string> Files(byte[] b) => new() { [AgentUpdater.FileName()!] = Sha(b) };

    [Fact]
    public async Task Agent_swaps_in_a_verified_binary_and_hands_over_to_the_watchdog()
    {
        if (OperatingSystem.IsWindows()) return;
        var bin = FakeAgent("9.9.9");
        var (exe, handler, launched) = NewHandler(bin);

        var outcome = await handler.HandleAsync(Payload(new AgentUpdate("9.9.9", Files(bin))), default);

        Assert.True(outcome.Success, outcome.Error);
        Assert.Equal(bin, await File.ReadAllBytesAsync(exe));
        Assert.Equal("old binary", await File.ReadAllTextAsync(exe + ".old"));
        Assert.True(File.Exists(Path.Combine(_dir, "update-pending.json")));
        Assert.Single(launched);

        // A second update while one is pending is refused.
        Assert.False((await handler.HandleAsync(Payload(new AgentUpdate("9.9.9", Files(bin))), default)).Success);
    }

    [Fact]
    public async Task Agent_refuses_bad_checksums_wrong_versions_and_consoles()
    {
        if (OperatingSystem.IsWindows()) return;
        var bin = FakeAgent("9.9.9");

        var (exe, handler, launched) = NewHandler(bin);
        var bad = await handler.HandleAsync(Payload(new AgentUpdate("9.9.9", new() { [AgentUpdater.FileName()!] = new string('0', 64) })), default);
        Assert.Contains("Checksum", bad.Error);
        Assert.Equal("old binary", await File.ReadAllTextAsync(exe));

        var wrong = FakeAgent("1.2.3");
        (exe, handler, _) = NewHandler(wrong);
        Assert.Contains("reports version '1.2.3'", (await handler.HandleAsync(Payload(new AgentUpdate("9.9.9", Files(wrong))), default)).Error);
        Assert.Equal("old binary", await File.ReadAllTextAsync(exe));

        (exe, handler, _) = NewHandler(bin, _ => null);
        Assert.Contains("console", (await handler.HandleAsync(Payload(new AgentUpdate("9.9.9", Files(bin))), default)).Error);
        Assert.Equal("old binary", await File.ReadAllTextAsync(exe));
        Assert.False(File.Exists(exe + ".old"));
        Assert.False(File.Exists(Path.Combine(_dir, "update-pending.json")));

        (_, handler, launched) = NewHandler(bin);
        var same = await handler.HandleAsync(Payload(new AgentUpdate(AgentInfo.Version, Files(bin))), default);
        Assert.True(same.Success);
        Assert.Empty(launched);
    }

    [Fact]
    public void New_agent_confirms_only_the_version_it_was_updated_to()
    {
        File.WriteAllText(Path.Combine(_dir, "update-pending.json"), JsonSerializer.Serialize(new { from = "0.1.0", to = "7.7.7" }));
        AgentUpdater.ConfirmIfPending(_dir);
        Assert.False(File.Exists(Path.Combine(_dir, "update-ok")));
        File.WriteAllText(Path.Combine(_dir, "update-pending.json"), JsonSerializer.Serialize(new { from = "0.1.0", to = AgentInfo.Version }));
        AgentUpdater.ConfirmIfPending(_dir);
        Assert.True(File.Exists(Path.Combine(_dir, "update-ok")));
    }

    private AgentUpdatePlan PlanWithFiles()
    {
        var exe = Path.Combine(_dir, "agent bin");   // a space checks the quoting
        File.WriteAllText(exe, "new");
        File.WriteAllText(exe + ".old", "old");
        var plan = AgentUpdater.Plan(exe, _dir, "0.1.0", "9.9.9");
        File.WriteAllText(plan.Pending, "{}");
        return plan;
    }

    private static async Task RunAsync(string file, params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true })!;
        await p.WaitForExitAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Linux_watchdog_keeps_a_confirmed_update_or_rolls_back(bool confirmed)
    {
        if (OperatingSystem.IsWindows()) return;
        var plan = PlanWithFiles();
        var log = Path.Combine(_dir, "restarts.log");
        // "Restarting" the confirmed agent writes the confirmation, like a new agent reaching the panel.
        var restart = confirmed ? $"echo r >> '{log}'; touch '{plan.Confirmed}'" : $"echo r >> '{log}'";
        await RunAsync("/bin/sh", "-c", AgentUpdater.LinuxScript(plan, restart, 2).Replace("sleep 3", "true"));

        Assert.Equal(confirmed ? "new" : "old", File.ReadAllText(plan.Exe));
        Assert.False(File.Exists(plan.Old));
        Assert.False(File.Exists(plan.Pending));
        Assert.Equal(confirmed ? 1 : 2, File.ReadAllLines(log).Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Windows_watchdog_keeps_a_confirmed_update_or_rolls_back(bool confirmed)
    {
        if (!OperatingSystem.IsWindows()) return;
        var plan = PlanWithFiles();
        var log = Path.Combine(_dir, "restarts.log");
        var start = confirmed ? $"Add-Content '{log}' s; Set-Content '{plan.Confirmed}' ok" : $"Add-Content '{log}' s";
        var script = AgentUpdater.WindowsScript(plan, $"Add-Content '{log}' x", start, 2).Replace("Start-Sleep 3", "");
        await RunAsync("powershell.exe", "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));

        Assert.Equal(confirmed ? "new" : "old", File.ReadAllText(plan.Exe));
        Assert.False(File.Exists(plan.Old));
        Assert.False(File.Exists(plan.Pending));
        Assert.Equal(confirmed ? 2 : 4, File.ReadAllLines(log).Length);
    }
}
