namespace GeoAssets.MAUI.Services.Navigation;

/// <summary>
/// XD01-646: which pages hold input the user hasn't saved yet — a page <see cref="Hold"/>s while it does and
/// <see cref="Release"/>s once saved or left — so the Back key asks before leaving them (<see cref="BackNavigationPolicy"/>).
/// One per app (singleton): Back is handled outside the page's component tree.
/// </summary>
internal sealed class UnsavedInputGuard
{
    private readonly HashSet<object> _holders = new(ReferenceEqualityComparer.Instance);
    private readonly Lock _lock = new();

    public bool HasUnsavedInput
    {
        get
        {
            lock (_lock) return _holders.Count > 0;
        }
    }

    public void Hold(object holder)
    {
        ArgumentNullException.ThrowIfNull(holder);
        lock (_lock) _holders.Add(holder);
    }

    public void Release(object holder)
    {
        ArgumentNullException.ThrowIfNull(holder);
        lock (_lock) _holders.Remove(holder);
    }

    /// <summary>The user chose to leave and discard: nothing is held any more.</summary>
    public void ReleaseAll()
    {
        lock (_lock) _holders.Clear();
    }
}
