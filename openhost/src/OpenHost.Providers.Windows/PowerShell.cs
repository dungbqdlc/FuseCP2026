namespace OpenHost.Providers.Windows;

internal static class PowerShell
{
    /// <summary>Single-quoted PowerShell literal. Inputs are validated first; doubling quotes is the second line of defence.</summary>
    public static string Quote(string s) => "'" + s.Replace("'", "''") + "'";

    /// <summary>Runs a script through stdin; $ErrorActionPreference=Stop turns any error into a non-zero exit.</summary>
    public static Task<CommandResult> RunAsync(ICommandRunner run, WinOsSettings os, string script, CancellationToken ct) =>
        run.RunCheckedAsync(os.PowerShell, os.PowerShellArgs, "$ErrorActionPreference = 'Stop'\n" + script + "\nexit 0\n", ct);
}
