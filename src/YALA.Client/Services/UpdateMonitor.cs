using Microsoft.JSInterop;

namespace YALA.Client.Services;

public sealed class UpdateMonitor(ApiClient api, ClientState state, IJSRuntime js)
{
    [JSInvokable]
    public async Task<bool> CheckForUpdate(string loadedBuild)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var current = await api.GetBuildInfoAsync(timeout.Token);
        if (current?.Build is not { Length: 8 } build || !build.All(Uri.IsHexDigit) ||
            string.Equals(build, loadedBuild, StringComparison.OrdinalIgnoreCase))
            return false;

        // Check after the network round trip. Work may have started while it was in flight.
        if (!state.IsBusy)
            await js.InvokeVoidAsync("yalaUpdates.reloadIfSafe", build);
        return true;
    }
}
