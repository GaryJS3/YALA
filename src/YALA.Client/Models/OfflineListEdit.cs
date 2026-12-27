namespace YALA.Client.Models;

public sealed record ListTarget(Guid Id, bool IsCreation = false);
public sealed record OfflineCheckedRow(ListTarget Target, DateTimeOffset? CheckedAt);
public sealed record ListSnapshotRequest(IReadOnlyList<Guid> Operations)
{
    public const int MaxOperations = 2000;
}
public sealed record OfflineListEdit(
    string Action, ListTarget? Target = null, Guid? CatalogItemId = null, string? Name = null,
    decimal Amount = 1, bool IsChecked = false, DateTimeOffset? CheckedAt = null,
    Guid? StoreId = null, IReadOnlyList<OfflineCheckedRow>? Rows = null);
