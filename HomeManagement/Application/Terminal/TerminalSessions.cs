using System.Collections.Concurrent;

namespace HomeManagement.Application.Terminal;

/// <summary>
/// Running terminal sessions of the hub.
/// </summary>
public sealed class TerminalSessions(TimeProvider timeProvider) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<Guid, TerminalSession> _sessions = new();

    /// <summary>
    /// The running session with this id, or a new one, e.g. when the hub was restarted since.
    /// </summary>
    public async Task<TerminalSession> GetOrStartAsync(Guid? id, int columns, int rows, CancellationToken cancellationToken)
    {
        if (id is { } existingId && _sessions.TryGetValue(existingId, out var existing))
        {
            return existing;
        }

        var session = await TerminalSession.StartAsync(columns, rows, timeProvider, cancellationToken);
        _sessions[session.Id] = session;
        _ = RemoveWhenCompletedAsync(session);
        return session;
    }

    public async ValueTask DisposeAsync()
    {
        var sessions = _sessions.Values.ToList();
        sessions.ForEach(x => x.Stop());
        await Task.WhenAll(sessions.Select(x => x.Completion));
    }

    private async Task RemoveWhenCompletedAsync(TerminalSession session)
    {
        try
        {
            await session.Completion;
        }
        finally
        {
            _sessions.TryRemove(session.Id, out _);
        }
    }
}
