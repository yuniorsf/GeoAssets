using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Tests.Components.Layout;

/// <summary>
/// An <see cref="IProjectSessionService"/> for the top bar's tests (XD01-506): <see cref="Open"/>/<see cref="Close"/>,
/// <see cref="MarkDirty"/>, <see cref="RaiseSaved"/> and a <see cref="SaveAsync"/> answering <see cref="Save"/> (counted).
/// Every other member throws.
/// </summary>
internal sealed class FakeTopBarSession : IProjectSessionService
{
    public Project? Current { get; private set; }
    public Project? RawCurrent => Current;
    public bool IsDirty { get; private set; }
    public IReadOnlyList<ProviderReconnectFailure> LastReconnectFailures => [];
    public Func<Task<ProjectCloseChoice>>? CloseRequested { get; set; }

    public int SaveCalls { get; private set; }

    /// <summary>What <see cref="SaveAsync"/> does; completes by default.</summary>
    public Func<Task> Save { get; set; } = () => Task.CompletedTask;

    public event EventHandler? DirtyChanged;
    public event EventHandler<Project>? Saved;
    public event EventHandler? CurrentChanged;

    public void Open(Project project)
    {
        Current = project;
        CurrentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Close()
    {
        Current = null;
        IsDirty = false;
        CurrentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void MarkDirty(bool dirty = true)
    {
        IsDirty = dirty;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RaiseSaved() => Saved?.Invoke(this, Current!);

    public Task SaveAsync(CancellationToken ct = default)
    {
        SaveCalls++;
        return Save();
    }

    public Task OpenAsync(Guid projectId, CancellationToken ct = default) => throw new NotSupportedException();
    public Task SaveAsAsync(string name, string description, CancellationToken ct = default) => throw new NotSupportedException();
    public Task DiscardChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public Task CloseAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public Task<bool> RequestCloseAsync() => throw new NotSupportedException();
    public void SetAssetTypeScope(ProjectAssetTypeScope scope) => throw new NotSupportedException();
    public void SetViewState(ProjectViewState viewState) => throw new NotSupportedException();
    public void SetLayerScope(ProjectLayerScope scope) => throw new NotSupportedException();
    public void ResetLayerScope() => throw new NotSupportedException();
    public Task<bool> CanAsync(string permissionCode, CancellationToken ct = default) => throw new NotSupportedException();
}
