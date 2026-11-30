using GeoAssets.Core.Localization;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.Localization;

/// <summary>
/// Base class for Blazor components that display localized text.
/// Automatically subscribes to <see cref="IJsonStringLocalizer.LocalizationChanged"/>
/// and calls <see cref="ComponentBase.StateHasChanged"/> so the component re-renders
/// whenever the active language changes — no manual wiring required.
///
/// <code>
/// @inherits LocalizedComponentBase
///
/// &lt;h1&gt;@L["app.title"]&lt;/h1&gt;
/// </code>
/// </summary>
public abstract class LocalizedComponentBase : ComponentBase, IDisposable
{
    [Inject] protected IJsonStringLocalizer L { get; set; } = null!;

    private bool _subscribed;

    /// <summary>
    /// Subscribes once, before the first <c>OnInitialized</c> (XD01-488): a component that overrides
    /// <c>OnInitialized</c> without calling the base still re-renders when the translations arrive.
    /// </summary>
    public override Task SetParametersAsync(ParameterView parameters)
    {
        if (!_subscribed)
        {
            L.LocalizationChanged += OnLocalizationChanged;
            _subscribed = true;
        }

        return base.SetParametersAsync(parameters);
    }

    private void OnLocalizationChanged(object? sender, EventArgs e) =>
        _ = InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing && _subscribed)
        {
            L.LocalizationChanged -= OnLocalizationChanged;
            _subscribed = false;
        }
    }
}
