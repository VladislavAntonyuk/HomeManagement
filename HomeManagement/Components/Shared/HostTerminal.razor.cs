using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace HomeManagement.Components.Shared;

/// <summary>
/// A terminal of the machine the hub runs on. The browser talks to the shell over its own WebSocket, not through the Blazor circuit,
/// so the session survives a page reload and the circuit's pause.
/// </summary>
public partial class HostTerminal(IJSRuntime jsRuntime) : ComponentBase, IAsyncDisposable
{
    private ElementReference _screen;
    private IJSObjectReference? _module;
    private IJSObjectReference? _terminal;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        try
        {
            _module = await jsRuntime.InvokeAsync<IJSObjectReference>("import", "./Components/Shared/HostTerminal.razor.js");
            _terminal = await _module.InvokeAsync<IJSObjectReference>("openTerminal", _screen, new
            {
                Input = Strings.Terminal_Input,
                Reconnecting = Strings.Terminal_Reconnecting,
                Ended = Strings.Terminal_Ended,
                TakenOver = Strings.Terminal_TakenOver
            });
        }
        catch (JSDisconnectedException)
        {
            // The page was closed while the terminal was loading.
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_terminal is not null)
            {
                await _terminal.InvokeVoidAsync("dispose");
                await _terminal.DisposeAsync();
            }

            if (_module is not null)
            {
                await _module.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
            // The browser has closed the page and the terminal with it.
        }
    }
}
