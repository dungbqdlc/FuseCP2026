using System.Text.Json;

namespace OpenHost.Providers;

/// <summary>
/// Runs one job type on the agent. Handlers must be idempotent: the panel may send
/// the same job again after a lost connection, and running it twice must not create duplicates.
/// </summary>
public interface IJobHandler
{
    string JobType { get; }

    Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken cancellationToken);
}

public sealed record JobOutcome(bool Success, object? Result = null, string? Error = null)
{
    public static JobOutcome Ok(object? result = null) => new(true, result);
    public static JobOutcome Fail(string error) => new(false, null, error);
}
