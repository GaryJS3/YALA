using System.Text.Json;
using YALA.Client.Models;

namespace YALA.Client.Services;

public static class OfflineListProjection
{
    public const string EditUri = "api/list/edit";
    public static OfflineListEdit? Read(QueuedMutation mutation) => mutation.Uri == EditUri && mutation.BodyJson is not null
        ? JsonSerializer.Deserialize<OfflineListEdit>(mutation.BodyJson) : null;

    public static List<ShoppingListRow> Apply(ListSnapshot snapshot, IEnumerable<QueuedMutation> pending)
    {
        var rows = snapshot.Rows.Select(x => x.Copy()).ToList();
        var aliases = new Dictionary<Guid, Guid>(snapshot.AppliedOperations);
        Guid Resolve(ListTarget target) => target.IsCreation ? aliases.GetValueOrDefault(target.Id, target.Id) : target.Id;
        foreach (var mutation in pending.Where(x => x.Error is null && !snapshot.AppliedOperations.ContainsKey(x.OperationId)))
        {
            var edit = Read(mutation);
            if (edit is null) continue;
            if (edit.Action == "add")
            {
                var row = rows.FirstOrDefault(x => edit.CatalogItemId is Guid catalogId ? x.CatalogItemId == catalogId
                    : string.Equals(x.Name, edit.Name?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (row is null)
                {
                    row = new ShoppingListRow { Id = mutation.OperationId, CreationOperationId = mutation.OperationId,
                        CatalogItemId = edit.CatalogItemId, Name = edit.Name ?? "Catalog item", Quantity = Math.Max(0.25m, edit.Amount) };
                    rows.Add(row);
                }
                else row.Quantity = Add(row.Quantity, edit.Amount);
                row.IsChecked = false;
                row.CheckedAt = null;
                aliases[mutation.OperationId] = row.Id;
                continue;
            }
            if (edit.Action == "clear")
            {
                foreach (var selected in edit.Rows ?? [])
                    rows.RemoveAll(x => x.Id == Resolve(selected.Target) && x.IsChecked && x.CheckedAt == selected.CheckedAt);
                continue;
            }
            var target = edit.Target is null ? null : rows.FirstOrDefault(x => x.Id == Resolve(edit.Target));
            if (target is null) continue;
            switch (edit.Action)
            {
                case "check": target.IsChecked = edit.IsChecked; target.CheckedAt = edit.IsChecked ? edit.CheckedAt : null; break;
                case "quantity": target.Quantity = Math.Max(0.25m, Add(target.Quantity, edit.Amount)); break;
                case "assign":
                    target.AssignedStoreId = edit.StoreId;
                    target.AssignedStoreName = snapshot.Stores.FirstOrDefault(x => x.Id == edit.StoreId)?.Name;
                    target.StorePrices = target.StorePrices.Select(x => x with { IsAssigned = x.StoreId == edit.StoreId }).ToArray();
                    break;
                case "remove": rows.Remove(target); break;
            }
        }
        return rows;
    }

    private static decimal Add(decimal value, decimal amount)
    {
        try { return value + amount; }
        catch (OverflowException) { return value; } // The server rejects the invalid operation on replay.
    }
}
