using YALA.Client.Models;

namespace YALA.Client.Services;

public sealed class ClientState
{
    public string? UserId { get; private set; }
    public void SetUser(string? userId) => UserId = userId;
    public Guid? CurrentHouseholdId { get; private set; }
    public string? CurrentHouseholdName { get; private set; }
    public IReadOnlyList<HouseholdChoice>? Households { get; private set; }
    public void SetHouseholds(HouseholdSnapshot snapshot)
    {
        Households = snapshot.Items;
        SetHousehold(snapshot.Current);
    }
    public bool IsOffline { get; private set; }
    public int PendingChanges { get; private set; }

    private int activeOperations;
    public bool IsBusy => activeOperations != 0;

    // Overlapping requests and queued work must all finish before a version reload.
    internal IDisposable BeginOperation()
    {
        activeOperations++;
        return new Operation(this);
    }

    private sealed class Operation(ClientState state) : IDisposable
    {
        public void Dispose() => state.activeOperations--;
    }

    public event Action? Changed;

    public void SetHousehold(HouseholdChoice? household)
    {
        CurrentHouseholdId = household?.Id;
        CurrentHouseholdName = household?.Name;
        Changed?.Invoke();
    }

    public void SetConnectivity(bool offline, int pendingChanges = 0)
    {
        IsOffline = offline;
        PendingChanges = pendingChanges;
        Changed?.Invoke();
    }
}
