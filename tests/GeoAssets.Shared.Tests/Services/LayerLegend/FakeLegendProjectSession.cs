using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// An <see cref="IProjectSessionService"/> for the legend's tests (XD01-504): <see cref="Open"/>/<see cref="Close"/> set the
/// current Project (raising <c>CurrentChanged</c>), <see cref="SetLayerScope"/> records the scope and applies it to the
/// current and raw Project, <see cref="ResetLayerScope"/> counts. Every other member throws.
/// </summary>
internal sealed class FakeLegendProjectSession : IProjectSessionService
{
    public Project? Current { get; private set; }
    public Project? RawCurrent { get; private set; }
    public bool IsDirty { get; private set; }
    public IReadOnlyList<ProviderReconnectFailure> LastReconnectFailures => [];
    public Func<Task<ProjectCloseChoice>>? CloseRequested { get; set; }

    public List<ProjectLayerScope> LayerScopeWrites { get; } = [];
    public int ResetLayerScopeCalls { get; private set; }

    public event EventHandler? DirtyChanged;
    public event EventHandler<Project>? Saved;
    public event EventHandler? CurrentChanged;

    public bool HasSubscribers => DirtyChanged is not null || Saved is not null || CurrentChanged is not null;

    /// <summary>Opens <paramref name="current"/> (its raw, unmerged form <paramref name="raw"/>, else itself).</summary>
    public void Open(Project current, Project? raw = null)
    {
        Current = current;
        RawCurrent = raw ?? current;
        CurrentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Close()
    {
        Current = null;
        RawCurrent = null;
        CurrentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RaiseSaved() => Saved?.Invoke(this, Current!);

    public void SetLayerScope(ProjectLayerScope scope)
    {
        LayerScopeWrites.Add(scope);
        if (Current is not null) Current.LayerScope = scope;
        if (RawCurrent is not null) RawCurrent.LayerScope = scope;
        IsDirty = true;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ResetLayerScope()
    {
        ResetLayerScopeCalls++;
        if (RawCurrent is not null) RawCurrent.LayerScope = null;
        IsDirty = true;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task OpenAsync(Guid projectId, CancellationToken ct = default) => throw new NotSupportedException();
    public Task SaveAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public Task SaveAsAsync(string name, string description, CancellationToken ct = default) => throw new NotSupportedException();
    public Task DiscardChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public Task CloseAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public Task<bool> RequestCloseAsync() => throw new NotSupportedException();
    public void SetAssetTypeScope(ProjectAssetTypeScope scope) => throw new NotSupportedException();
    public void SetViewState(ProjectViewState viewState) => throw new NotSupportedException();
    public Task<bool> CanAsync(string permissionCode, CancellationToken ct = default) => throw new NotSupportedException();
}
