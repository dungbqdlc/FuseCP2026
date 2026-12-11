using OpenHost.Agent;
using OpenHost.Agent.Handlers;
using OpenHost.Providers;

// Usage:
//   openhost-agent enroll --panel https://panel.example.com --token <token> [--data-dir DIR] [--insecure]
//   openhost-agent run [--data-dir DIR]            (default; what systemd / the Windows service runs)
//   openhost-agent version

string? Arg(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
var command = args.FirstOrDefault(a => !a.StartsWith('-')) ?? "run";
var dataDir = Arg("--data-dir") ?? AgentState.DefaultDataDir();

switch (command)
{
    case "version":
        Console.WriteLine(AgentInfo.Version);
        return 0;

    case "enroll":
        var panel = Arg("--panel");
        var token = Arg("--token");
        if (panel is null || token is null)
        {
            Console.Error.WriteLine("enroll requires --panel <url> and --token <token>");
            return 2;
        }
        var state = await Enrollment.EnrollAsync(panel, token, dataDir, args.Contains("--insecure"));
        Console.WriteLine($"Enrolled as server {state.ServerId}. Start the service to connect.");
        return 0;

    case "run":
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddSystemd();
        builder.Services.AddWindowsService(o => o.ServiceName = "OpenHostAgent");
        builder.Services.AddSingleton(new AgentRunOptions(dataDir));
        builder.Services.AddSingleton<IJobHandler, PingHandler>();
        builder.Services.AddSingleton<IJobHandler, SystemInfoHandler>();
        builder.Services.AddSingleton<IJobHandler>(new AgentUpdateHandler(dataDir, (file, ct) => AgentUpdater.DownloadAsync(dataDir, file, ct)));
        ProviderRegistration.AddProviders(builder.Services, dataDir);
        builder.Services.AddSingleton(sp => new AgentConnection(
            sp.GetServices<IJobHandler>(), sp.GetRequiredService<ILogger<AgentConnection>>(),
            ProviderRegistration.ExtraCapabilities(dataDir),
            onWelcome: () => AgentUpdater.ConfirmIfPending(dataDir)));
        builder.Services.AddHostedService<AgentWorker>();
        await builder.Build().RunAsync();
        return 0;

    default:
        Console.Error.WriteLine($"Unknown command '{command}'. Use enroll, run or version.");
        return 2;
}
