using System.Net;
using YALA.Client.Services;

namespace YALA.Tests;

public sealed class UpdateMonitorTests
{
    [Theory]
    [InlineData("abcd1234")]
    [InlineData("ABCD1234")]
    [InlineData("unknown")]
    [InlineData("zzzzzzzz")]
    public async Task Unchanged_or_invalid_build_never_requests_reload(string build)
    {
        using var fixture = new ClientFixture(_ => Task.FromResult(StubHttpHandler.Json(new { build })));
        var monitor = new UpdateMonitor(fixture.Api, fixture.State, fixture.Storage);
        Assert.False(await monitor.CheckForUpdate("abcd1234"));
        Assert.Empty(fixture.Storage.ReloadRequests);
    }

    [Fact]
    public async Task Update_waits_for_overlapping_save_and_sync_even_if_started_during_version_check()
    {
        var version = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var fixture = new ClientFixture(async request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/version")
            {
                await version.Task;
                return StubHttpHandler.Json(new { build = "1234abcd" });
            }
            await (request.RequestUri.AbsolutePath == "/api/stores/save" ? save : sync).Task;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var monitor = new UpdateMonitor(fixture.Api, fixture.State, fixture.Storage);
        var check = monitor.CheckForUpdate("abcd1234");
        var saving = fixture.Api.SaveStoreAsync(null, "Store");
        await fixture.Queue.EnqueueAsync(fixture.Mutation());
        var syncing = fixture.Sync.FlushAsync();
        version.SetResult();
        Assert.True(await check);
        Assert.Empty(fixture.Storage.ReloadRequests);
        save.SetResult();
        await saving;
        Assert.True(await monitor.CheckForUpdate("abcd1234"));
        Assert.Empty(fixture.Storage.ReloadRequests);
        sync.SetResult();
        await syncing;
        Assert.True(await monitor.CheckForUpdate("abcd1234"));
        Assert.Equal("1234abcd", Assert.Single(fixture.Storage.ReloadRequests));
    }
}
