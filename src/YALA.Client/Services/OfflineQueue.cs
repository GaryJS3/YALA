using System.Text.Json;
using Microsoft.JSInterop;

namespace YALA.Client.Services;

public sealed class OfflineQueue(IJSRuntime js)
{
    private const string StorageKey = "yala.pending-mutations.v2";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public async Task<bool> HasLegacyChangesAsync() =>
        !string.IsNullOrWhiteSpace(await js.InvokeAsync<string?>("localStorage.getItem", "yala.pending-mutations"));

    public Task DiscardLegacyAsync() => js.InvokeVoidAsync("localStorage.removeItem", "yala.pending-mutations").AsTask();

    public async Task<IReadOnlyList<QueuedMutation>> GetAsync()
    {
        try
        {
            var json = await js.InvokeAsync<string?>("localStorage.getItem", StorageKey);
            if (string.IsNullOrWhiteSpace(json)) return [];
            var mutations = JsonSerializer.Deserialize<List<QueuedMutation>>(json, Options)
                ?? throw new JsonException("The saved queue is not a list.");
            foreach (var mutation in mutations)
            {
                if (mutation is null || mutation.OperationId == Guid.Empty || mutation.HouseholdId == Guid.Empty ||
                    string.IsNullOrWhiteSpace(mutation.UserId) || mutation.Method != "POST" ||
                    mutation.Uri is not ("api/list/quick-add" or "api/list/add" or "api/list/toggle" or "api/list/quantity"
                        or "api/list/remove" or "api/list/assign-store" or "api/list/clear-checked" or OfflineListProjection.EditUri))
                    throw new JsonException("Invalid saved change.");
                if (mutation.Uri == OfflineListProjection.EditUri &&
                    (OfflineListProjection.Read(mutation) is not { } edit || edit.Rows?.Any(x => x?.Target is null) == true))
                    throw new JsonException("Invalid saved list edit.");
            }
            return mutations;
        }
        catch (Exception ex) when (ex is JSException or JsonException)
        {
            throw new InvalidOperationException("Saved changes could not be read from this browser. They have been kept. Do not clear browser data; try reopening YALA.", ex);
        }
    }

    public Task EnqueueAsync(QueuedMutation mutation) =>
        UpdateAsync(mutation.OperationId, JsonSerializer.Serialize(mutation, Options));

    public Task RemoveAsync(Guid operationId) => UpdateAsync(operationId, null);

    private async Task UpdateAsync(Guid operationId, string? replacement)
    {
        try { await js.InvokeVoidAsync("yalaOfflineQueue.update", StorageKey, operationId.ToString(), replacement); }
        catch (JSException ex)
        {
            throw new InvalidOperationException("Could not update saved changes. Check your browser storage and sync before editing again.", ex);
        }
    }
}

public sealed class QueuedMutation
{
    public bool Sent { get; set; }
    public string UserId { get; set; } = "";
    public Guid HouseholdId { get; set; }
    public string? Error { get; set; }
    [System.Text.Json.Serialization.JsonRequired]
    public Guid OperationId { get; set; } = Guid.NewGuid();
    public string Method { get; set; } = "POST";
    public string Uri { get; set; } = "";
    public string? BodyJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
