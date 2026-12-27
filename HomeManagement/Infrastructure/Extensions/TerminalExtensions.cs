using HomeManagement.Application.Terminal;

namespace HomeManagement.Infrastructure.Extensions;

public static class TerminalExtensions
{
    // Finds a connection that was lost without closing, e.g. of a phone that left the Wi-Fi.
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(15);

    public static void AddTerminal(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<TerminalSessions>();
    }

    /// <summary>
    /// The WebSocket of the terminal on the Home page.
    /// </summary>
    public static void MapTerminal(this WebApplication app)
    {
        // CONNECT opens a WebSocket over HTTP/2, which browsers use with HTTPS.
        app.MapMethods("/terminal", [HttpMethods.Get, HttpMethods.Connect], async (
                HttpContext context,
                TerminalSessions sessions,
                IHostApplicationLifetime lifetime,
                Guid? session,
                int columns,
                int rows) =>
            {
                if (!context.WebSockets.IsWebSocketRequest || !IsSameOrigin(context.Request))
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                // Without ApplicationStopping an open terminal would delay the restart of the hub.
                using var stopping = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
                var terminal = await sessions.GetOrStartAsync(session, columns, rows, stopping.Token);
                using var client = await context.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext
                {
                    KeepAliveInterval = KeepAlive,
                    KeepAliveTimeout = KeepAlive
                });
                await terminal.RunClientAsync(client, columns, rows, stopping.Token);
            })
            .RequireAuthorization()
            .RequireHost(AppHosts.GetUiHosts(app.Configuration));
    }

    // Browsers let any page open a WebSocket to any host and may add the sign-in cookie, also for Frigate on another port of the hub.
    private static bool IsSameOrigin(HttpRequest request)
        => Uri.TryCreate(request.Headers.Origin, UriKind.Absolute, out var origin)
           && origin.Authority.Equals(request.Host.Value, StringComparison.OrdinalIgnoreCase);
}
