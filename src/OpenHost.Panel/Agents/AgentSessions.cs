using System.Collections.Concurrent;
using System.Threading.Channels;

namespace OpenHost.Panel.Agents;

/// <summary>Live agent connections. Used to wake a connection's dispatcher when a job is queued.</summary>
public class AgentSessions
{
    private readonly ConcurrentDictionary<Guid, AgentSession> _sessions = new();

    public AgentSession Open(Guid serverId)
    {
        var session = new AgentSession(serverId);
        _sessions.AddOrUpdate(serverId, session, (_, old) =>
        {
            old.Close(); // a reconnecting agent replaces its stale stream
            return session;
        });
        return session;
    }

    public void Remove(AgentSession session) =>
        _sessions.TryRemove(new KeyValuePair<Guid, AgentSession>(session.ServerId, session));

    public bool IsConnected(Guid serverId) => _sessions.ContainsKey(serverId);

    public void Notify(Guid serverId)
    {
        if (_sessions.TryGetValue(serverId, out var s)) s.Wake();
    }
}

public sealed class AgentSession(Guid serverId)
{
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly CancellationTokenSource _closed = new();

    public Guid ServerId { get; } = serverId;
    public CancellationToken Closed => _closed.Token;

    public void Wake() => _wake.Writer.TryWrite(true);
    public void Close() { try { _closed.Cancel(); } catch (ObjectDisposedException) { } }

    /// <summary>Waits until woken or until <paramref name="poll"/> elapses (a safety net for missed wakes).</summary>
    public async Task WaitAsync(TimeSpan poll, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(poll);
        try { await _wake.Reader.ReadAsync(timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
    }
}
