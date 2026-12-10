namespace OpenHost.Providers.Windows;

internal static class PowerShell
{
    /// <summary>Single-quoted PowerShell literal. Inputs are validated first; doubling quotes is the second line of defence.</summary>
    public static string Quote(string s) => "'" + s.Replace("'", "''") + "'";

    /// <summary>
    /// Runs a script passed as one -Command argument, so it is parsed as a whole and any error ends it with a
    /// non-zero exit (stdin scripts run line by line and keep going after errors). Scripts hold only validated
    /// names; secrets go through <paramref name="stdin"/> and are read with [Console]::In.ReadLine().
    /// </summary>
    public static Task<CommandResult> RunAsync(ICommandRunner run, WinOsSettings os, string script, CancellationToken ct, string? stdin = null) =>
        run.RunCheckedAsync(os.PowerShell, [.. os.PowerShellArgs, "-Command", "$ErrorActionPreference = 'Stop'; " + script], stdin ?? "", ct);
}
