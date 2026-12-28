namespace HomeManagement.Components;

/// <summary>
/// Runs one refresh of a <see cref="LiveComponentBase"/> at a time.
/// Changes that arrive during a refresh cause one more after it, so a burst does not pile up and the last change is always shown.
/// Use it on the dispatcher of the component only.
/// </summary>
public sealed class LiveRefresh(Func<Task> refresh)
{
    private bool _isRunning;
    private bool _isRequested;

    public async Task RunAsync()
    {
        _isRequested = true;
        if (_isRunning)
        {
            return;
        }

        _isRunning = true;
        try
        {
            while (_isRequested)
            {
                _isRequested = false;
                await refresh();
            }
        }
        finally
        {
            _isRunning = false;
        }
    }
}
