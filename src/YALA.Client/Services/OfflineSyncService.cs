using System.Text.Json;
using YALA.Client.Models;

namespace YALA.Client.Services;

public sealed class OfflineSyncService(ApiClient api, OfflineQueue queue, ClientState state)
{
    private readonly SemaphoreSlim gate = new(1, 1);

    private static IEnumerable<Guid> ReceiptIds(IEnumerable<QueuedMutation> pending) =>
        pending.Where(x => x.Uri == OfflineListProjection.EditUri).SelectMany(x =>
        {
            var edit = OfflineListProjection.Read(x);
            return new[] { x.OperationId }.Concat(edit?.Target is { IsCreation: true } target ? [target.Id] : [])
                .Concat(edit?.Rows?.Where(r => r.Target.IsCreation).Select(r => r.Target.Id) ?? []);
        }).Distinct();

    public async Task<ListSnapshot> GetSnapshotAsync()
    {
        await gate.WaitAsync();
        try
        {
            var pending = await GetPendingAsync();
            var ids = ReceiptIds(pending).ToArray();
            return ids.Length == 0 ? await api.GetListAsync() : await api.GetListSnapshotAsync(ids);
        }
        finally { gate.Release(); }
    }

    // Call only after persisting the matching server snapshot; a reload must not lose optimistic edits.
    public async Task AcknowledgeAsync(ListSnapshot snapshot)
    {
        await gate.WaitAsync();
        try
        {
            foreach (var mutation in await GetPendingAsync())
                if (mutation.Uri == OfflineListProjection.EditUri && snapshot.AppliedOperations.ContainsKey(mutation.OperationId))
                    await queue.RemoveAsync(mutation.OperationId);
        }
        finally { gate.Release(); }
    }

    public async Task<IReadOnlyList<QueuedMutation>> GetPendingAsync() =>
        (await queue.GetAsync()).Where(x => x.UserId == state.UserId && x.HouseholdId == state.CurrentHouseholdId).ToArray();

    public async Task ExecuteAsync(string uri, object? body)
    {
        using var operation = state.BeginOperation();
        if (state.UserId is null || state.CurrentHouseholdId is not Guid householdId)
            throw new InvalidOperationException("Choose a household before changing the list.");

        var mutation = new QueuedMutation
        {
            UserId = state.UserId,
            HouseholdId = householdId,
            Uri = uri,
            BodyJson = body is null ? null : JsonSerializer.Serialize(body)
        };
        await gate.WaitAsync();
        try
        {
            // Keep later edits behind earlier offline edits, preserving their order.
            var pending = await GetPendingAsync();
            if (uri == OfflineListProjection.EditUri && ReceiptIds(pending.Append(mutation)).Count() > ListSnapshotRequest.MaxOperations)
                throw new InvalidOperationException("Sync your saved changes before editing more items.");
            if (pending.Any(x => x.Error is null))
            {
                await queue.EnqueueAsync(mutation);
                await FlushCoreAsync();
                return;
            }
            // Persist before sending so an interrupted request can reuse the same operation ID.
            var trackReceipt = uri == OfflineListProjection.EditUri;
            if (trackReceipt) await queue.EnqueueAsync(mutation);
            try
            {
                await api.SendQueuedAsync(mutation);
                if (trackReceipt)
                {
                    mutation.Sent = true;
                    await queue.EnqueueAsync(mutation);
                }
                state.SetConnectivity(false, (await GetPendingAsync()).Count);
            }
            catch (Exception ex) when (IsConnectionFailure(ex))
            {
                if (!trackReceipt) await queue.EnqueueAsync(mutation);
                state.SetConnectivity(true, (await GetPendingAsync()).Count);
            }
            catch (ApiException) when (trackReceipt)
            {
                await queue.RemoveAsync(mutation.OperationId);
                throw;
            }
        }
        finally { gate.Release(); }
    }

    public async Task FlushAsync()
    {
        using var operation = state.BeginOperation();
        await gate.WaitAsync();
        try { await FlushCoreAsync(); }
        finally { gate.Release(); }
    }

    private async Task FlushCoreAsync()
    {
        foreach (var mutation in await GetPendingAsync())
        {
            if (mutation.Error is not null || mutation.Sent) continue;
            try
            {
                await api.SendQueuedAsync(mutation);
                if (mutation.Uri == OfflineListProjection.EditUri) { mutation.Sent = true; await queue.EnqueueAsync(mutation); }
                else await queue.RemoveAsync(mutation.OperationId);
            }
            catch (Exception ex) when (IsConnectionFailure(ex))
            {
                state.SetConnectivity(true, (await GetPendingAsync()).Count);
                return;
            }
            catch (ApiException ex)
            {
                mutation.Error = ex.Message;
                await queue.EnqueueAsync(mutation);
            }
        }
        state.SetConnectivity(false, (await GetPendingAsync()).Count);
    }

    public async Task RetryAsync(Guid operationId)
    {
        using var operation = state.BeginOperation();
        await gate.WaitAsync();
        try
        {
            var mutation = (await GetPendingAsync()).FirstOrDefault(x => x.OperationId == operationId);
            if (mutation is null) return;
            mutation.Error = null;
            await queue.EnqueueAsync(mutation);
            await FlushCoreAsync();
        }
        finally { gate.Release(); }
    }

    public async Task DiscardAsync(Guid operationId)
    {
        await gate.WaitAsync();
        try
        {
            if ((await GetPendingAsync()).Any(x => x.OperationId == operationId)) await queue.RemoveAsync(operationId);
            state.SetConnectivity(state.IsOffline, (await GetPendingAsync()).Count);
        }
        finally { gate.Release(); }
    }

    public static bool IsConnectionFailure(Exception ex) =>
        ex is HttpRequestException { StatusCode: null } or TaskCanceledException;
}
