using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using YALA.Client.Models;
using YALA.Data;
using YALA.Data.Entities;

namespace YALA.Services;

public sealed partial class ShoppingListService
{
    public async Task<ListSnapshot> GetSnapshotAsync(IReadOnlyList<Guid> operations, CancellationToken ct)
    {
        if (operations.Count > ListSnapshotRequest.MaxOperations)
            throw new ArgumentException($"Sync at most {ListSnapshotRequest.MaxOperations} saved changes at a time.");
        var household = await RequireHouseholdAsync(ct);
        await using var db = await dbContextFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var rows = await GetRowsCoreAsync(db, household, ct);
        var receipts = await db.ShoppingListOperations.AsNoTracking().Where(x => x.HouseholdId == household.HouseholdId
            && x.UserId == household.UserId && x.Action == nameof(EditAsync) && operations.Contains(x.Id)).ToListAsync(ct);
        return new ListSnapshot { Rows = rows.ToList(), AppliedOperations = receipts.ToDictionary(x => x.Id, x => JsonSerializer.Deserialize<Guid>(x.Result)) };
    }

    public Task<Guid> EditAsync(OfflineListEdit command, Guid operationId, CancellationToken ct = default) =>
        ApplyAsync(nameof(EditAsync), operationId, async (db, household) =>
        {
            if (command.Action == "add")
            {
                if (command.CatalogItemId is not Guid itemId)
                    return (await AddByNameAsync(db, household, command.Name, ct)).Id;

                var item = await db.CatalogItems.SingleOrDefaultAsync(x => x.Id == itemId && x.HouseholdId == household.HouseholdId && !x.IsArchived, ct)
                    ?? throw new InvalidOperationException("That item is no longer in this household's catalog.");
                return (await AddRowAsync(db, household, item, null, ct)).Id;
            }
            if (command.Action == "clear")
            {
                if (command.Rows is null || command.Rows.Count > 2000 || command.Rows.Any(x => x is null || x.Target is null))
                    throw new ArgumentException("Identify the checked items to clear.");
                var rows = new List<CheckedListRow>();
                foreach (var selected in command.Rows.Distinct())
                    rows.Add(new(await ResolveTargetAsync(db, household, selected.Target, ct), selected.CheckedAt));
                await ClearRowsAsync(db, household, rows, ct);
                return Guid.Empty;
            }
            if (command.Target is null) throw new ArgumentException("Identify the list item to edit.");
            var targetId = await ResolveTargetAsync(db, household, command.Target, ct);
            var target = await db.ShoppingListItems.SingleOrDefaultAsync(x => x.Id == targetId && x.HouseholdId == household.HouseholdId, ct);
            if (target is null && command.Action == "remove") return targetId;
            if (target is null) throw new InvalidOperationException("This item was removed from the list. Discard this change or add the item again.");
            switch (command.Action)
            {
                case "check":
                    if (command.IsChecked && command.CheckedAt is null) throw new ArgumentException("A checked item needs a check timestamp.");
                    target.IsChecked = command.IsChecked;
                    target.CheckedAt = command.IsChecked ? command.CheckedAt : null;
                    break;
                case "quantity": target.Quantity = Math.Max(0.25m, AddQuantity(target.Quantity, command.Amount)); break;
                case "assign":
                    if (command.StoreId is Guid storeId && !await db.Stores.AnyAsync(x => x.Id == storeId && x.HouseholdId == household.HouseholdId && x.IsActive, ct))
                        throw new InvalidOperationException("That store is no longer available in this household.");
                    target.AssignedStoreId = command.StoreId;
                    break;
                case "remove": db.ShoppingListItems.Remove(target); break;
                default: throw new ArgumentException("Unknown list action.");
            }
            return targetId;
        }, ct);

    private static async Task<Guid> ResolveTargetAsync(ApplicationDbContext db, CurrentHouseholdContext household, ListTarget target, CancellationToken ct)
    {
        if (!target.IsCreation) return target.Id;
        var receipt = await db.ShoppingListOperations.FindAsync([household.HouseholdId, household.UserId, target.Id], ct);
        if (receipt?.Action != nameof(EditAsync)) throw new InvalidOperationException("The original addition has not synced. Retry it before this change.");
        return JsonSerializer.Deserialize<Guid>(receipt.Result);
    }
}
