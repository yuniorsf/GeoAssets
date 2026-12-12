using GeoAssets.Shared.Localization;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.MAUI;

public sealed partial class WebApp
{
    [Inject] private DeviceCultureService CultureService { get; set; } = default!;

    /// <summary>XD01-647: resolves the culture once at start-up (the user's choice, else the device's), as the Web's App does.</summary>
    protected override Task OnInitializedAsync() => CultureService.InitAsync();
}
