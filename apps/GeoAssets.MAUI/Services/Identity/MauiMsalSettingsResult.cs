namespace GeoAssets.MAUI.Services.Identity;

/// <summary>Either valid <see cref="MauiMsalSettings"/> or the reason there are none.</summary>
internal sealed record MauiMsalSettingsResult(MauiMsalSettings? Settings, string? Problem)
{
    public static MauiMsalSettingsResult Valid(MauiMsalSettings settings) => new(settings, null);

    public static MauiMsalSettingsResult Invalid(string problem) => new(null, problem);
}
