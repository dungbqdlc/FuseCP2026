using System.Diagnostics;
using System.Text;

namespace OpenHost.Providers;

public sealed record CommandResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>
/// Runs programs without a shell: arguments are passed as a list, so values can never be
/// interpreted as shell syntax. Secrets go through <c>stdin</c>, never argv (argv is visible in ps).
/// </summary>
public interface ICommandRunner
{
    Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, string? stdin = null, CancellationToken ct = default);
}

public sealed class ProcessCommandRunner : ICommandRunner
{
    public async Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, string? stdin = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {file}");
        if (stdin is not null)
        {
            await p.StandardInput.WriteAsync(stdin.AsMemory(), ct);
            p.StandardInput.Close();
        }
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        return new CommandResult(p.ExitCode, await stdout, await stderr);
    }
}

public static class CommandRunnerExtensions
{
    /// <summary>Runs and throws with the program's stderr when it exits non-zero.</summary>
    public static async Task<CommandResult> RunCheckedAsync(this ICommandRunner r, string file, IReadOnlyList<string> args, string? stdin = null, CancellationToken ct = default)
    {
        var res = await r.RunAsync(file, args, stdin, ct);
        if (!res.Ok)
        {
            var msg = new StringBuilder($"{Path.GetFileName(file)} exited with {res.ExitCode}");
            var err = (string.IsNullOrWhiteSpace(res.StdErr) ? res.StdOut : res.StdErr).Trim();
            if (err.Length > 0) msg.Append(": ").Append(err.Length > 500 ? err[..500] : err);
            throw new InvalidOperationException(msg.ToString());
        }
        return res;
    }

    /// <summary>Runs a command given as ["program", "arg", ...], e.g. from settings.</summary>
    public static Task<CommandResult> RunCheckedAsync(this ICommandRunner r, IReadOnlyList<string> command, CancellationToken ct = default) =>
        r.RunCheckedAsync(command[0], command.Skip(1).ToArray(), null, ct);
}
