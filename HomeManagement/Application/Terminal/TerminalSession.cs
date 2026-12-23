using System.Net.WebSockets;
using System.Text.Json;
using Porta.Pty;

namespace HomeManagement.Application.Terminal;

/// <summary>
/// A login shell on a pseudoterminal, so programs behave as over SSH: prompts, passwords without echo, colors, Ctrl+C and full-screen programs.
/// One browser is connected to it at a time. The shell keeps running for a while without one, e.g. when a phone is locked or the page is reloaded.
/// </summary>
/// <remarks>
/// Binary messages are terminal input and output, text messages are JSON: <see cref="ClientMessage"/> from the browser, <see cref="ServerMessage"/> to it.
/// </remarks>
public sealed class TerminalSession
{
    // Close codes from the range for applications, handled in HostTerminal.razor.js.
    private const WebSocketCloseStatus TakenOver = (WebSocketCloseStatus)4000;
    private const WebSocketCloseStatus Ended = (WebSocketCloseStatus)4001;

    private const int HistoryLimit = 256 * 1024;

    // Output the browser has not shown yet. Without a limit, Ctrl+C on an endless output would take effect only after a long backlog.
    private const int UnacknowledgedLimit = 512 * 1024;

    private const int MaxColumns = 1000;
    private const int MaxRows = 500;

    private static readonly TimeSpan DetachedLifetime = TimeSpan.FromMinutes(30);

    // Background processes keep the terminal open after the shell exits, so the rest of the output is read only for this long.
    private static readonly TimeSpan ExitDrainTime = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    private readonly IPtyConnection _pty;
    private readonly ITimer _expiration;
    private readonly TerminalHistory _history = new(HistoryLimit);

    // Not disposed: the exit of the shell may be reported after the session has ended.
    private readonly CancellationTokenSource _stop = new();

    // Guards everything below and sending to the client.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WebSocket? _client;
    private int _unacknowledged;
    private TaskCompletionSource? _acknowledged;
    private bool _ended;

    private TerminalSession(IPtyConnection pty, TimeProvider timeProvider)
    {
        _pty = pty;
        _expiration = timeProvider.CreateTimer(_ => Stop(), null, DetachedLifetime, Timeout.InfiniteTimeSpan);
        _pty.ProcessExited += (_, _) => _stop.CancelAfter(ExitDrainTime);
        if (_pty.HasExited)
        {
            _stop.CancelAfter(ExitDrainTime);
        }

        Completion = ReadOutputAsync();
    }

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>
    /// Completes when the shell has exited or was stopped.
    /// </summary>
    public Task Completion { get; }

    public static async Task<TerminalSession> StartAsync(int columns, int rows, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var options = new PtyOptions
        {
            // PowerShell is only for running the hub on a development machine.
            App = OperatingSystem.IsWindows() ? "powershell.exe" : Environment.GetEnvironmentVariable("SHELL") ?? "/bin/bash",
            CommandLine = OperatingSystem.IsWindows() ? ["-NoLogo"] : ["-l"],
            Cwd = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Cols = Math.Clamp(columns, 1, MaxColumns),
            Rows = Math.Clamp(rows, 1, MaxRows),
            UseAsyncIo = true
        };

        // A systemd service may have no locale, and then the shell does not handle Ukrainian text.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LANG")))
        {
            options.Environment["LANG"] = "C.UTF-8";
        }

        return new TerminalSession(await PtyProvider.SpawnAsync(options, cancellationToken), timeProvider);
    }

    public void Stop() => _stop.Cancel();

    /// <summary>
    /// Connects the browser to the shell, instead of the one connected before, until the browser disconnects or the shell exits.
    /// </summary>
    public async Task RunClientAsync(WebSocket client, int columns, int rows, CancellationToken cancellationToken)
    {
        await AttachAsync(client);
        try
        {
            Resize(columns, rows);
            await ReadInputAsync(client, cancellationToken);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
        {
            // The browser is gone, or the shell exited while it was typing.
        }
        finally
        {
            await DetachAsync(client);
        }
    }

    private async Task AttachAsync(WebSocket client)
    {
        // A connection that was lost without closing may still be blocked in sending.
        if (!await _gate.WaitAsync(CloseTimeout))
        {
            _client?.Abort();
            await _gate.WaitAsync();
        }

        try
        {
            await CloseClientAsync(TakenOver);
            _client = client;
            _expiration.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

            await SendAsync(JsonSerializer.SerializeToUtf8Bytes(new ServerMessage(Id), JsonSerializerOptions.Web), WebSocketMessageType.Text);
            await SendOutputAsync(_history.Content);
            if (_ended)
            {
                await CloseClientAsync(Ended);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task DetachAsync(WebSocket client)
    {
        await _gate.WaitAsync();
        try
        {
            if (_client != client)
            {
                return;
            }

            await CloseClientAsync(WebSocketCloseStatus.NormalClosure);
            if (!_ended)
            {
                _expiration.Change(DetachedLifetime, Timeout.InfiniteTimeSpan);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReadInputAsync(WebSocket client, CancellationToken cancellationToken)
    {
        var buffer = new byte[8 * 1024];
        while (true)
        {
            var message = await client.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            switch (message.MessageType)
            {
                case WebSocketMessageType.Close:
                    return;
                case WebSocketMessageType.Binary:
                    await _pty.WriterStream.WriteAsync(buffer.AsMemory(0, message.Count), cancellationToken);
                    await _pty.WriterStream.FlushAsync(cancellationToken);
                    break;
                default:
                    await HandleAsync(client, JsonSerializer.Deserialize<ClientMessage>(buffer.AsSpan(0, message.Count), JsonSerializerOptions.Web)!);
                    break;
            }
        }
    }

    private async Task HandleAsync(WebSocket client, ClientMessage message)
    {
        if (message is { Columns: { } columns, Rows: { } rows })
        {
            Resize(columns, rows);
        }

        if (message.Acknowledged is { } acknowledged)
        {
            await _gate.WaitAsync();
            try
            {
                if (_client == client)
                {
                    _unacknowledged -= acknowledged;
                    ContinueOutputIfAcknowledged();
                }
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private void Resize(int columns, int rows)
    {
        try
        {
            _pty.Resize(Math.Clamp(columns, 1, MaxColumns), Math.Clamp(rows, 1, MaxRows));
        }
        catch (InvalidOperationException)
        {
            // The shell has just exited.
        }
    }

    private async Task ReadOutputAsync()
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (await _pty.ReaderStream.ReadAsync(buffer, _stop.Token) is > 0 and var count)
            {
                await _gate.WaitAsync();
                Task? acknowledged;
                try
                {
                    _history.Append(buffer.AsSpan(0, count));
                    await SendOutputAsync(buffer.AsMemory(0, count));
                    acknowledged = _acknowledged?.Task;
                }
                finally
                {
                    _gate.Release();
                }

                if (acknowledged is not null)
                {
                    await acknowledged.WaitAsync(_stop.Token);
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException)
        {
            // The session was stopped, or the terminal was closed by its last process.
        }
        finally
        {
            await EndAsync();
        }
    }

    private async Task EndAsync()
    {
        await _expiration.DisposeAsync();
        await _gate.WaitAsync();
        try
        {
            _ended = true;
            await CloseClientAsync(Ended);
        }
        finally
        {
            _gate.Release();
        }

        await _pty.KillAsync();
        _pty.Dispose();
    }

    // The methods below are called with the gate taken.

    private async Task SendOutputAsync(ReadOnlyMemory<byte> output)
    {
        await SendAsync(output, WebSocketMessageType.Binary);
        if (_client is null)
        {
            return;
        }

        _unacknowledged += output.Length;
        if (_unacknowledged > UnacknowledgedLimit)
        {
            _acknowledged ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private void ContinueOutputIfAcknowledged()
    {
        if (_unacknowledged <= UnacknowledgedLimit)
        {
            _acknowledged?.TrySetResult();
            _acknowledged = null;
        }
    }

    private async Task SendAsync(ReadOnlyMemory<byte> data, WebSocketMessageType type)
    {
        if (_client is null)
        {
            return;
        }

        try
        {
            await _client.SendAsync(data, type, endOfMessage: true, CancellationToken.None);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Reading the input fails too and detaches the client.
        }
    }

    private async Task CloseClientAsync(WebSocketCloseStatus status)
    {
        if (_client is { State: WebSocketState.Open or WebSocketState.CloseReceived } client)
        {
            try
            {
                using var timeout = new CancellationTokenSource(CloseTimeout);
                await client.CloseOutputAsync(status, null, timeout.Token);
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
            {
                // It is gone already.
            }
        }

        _client = null;
        _unacknowledged = 0;
        ContinueOutputIfAcknowledged();
    }

    /// <summary>
    /// The new size of the terminal, or how many bytes of the output are shown.
    /// </summary>
    private sealed record ClientMessage(int? Columns, int? Rows, int? Acknowledged);

    /// <summary>
    /// The first message to the browser. The next one is the output so far.
    /// </summary>
    private sealed record ServerMessage(Guid Session);
}
