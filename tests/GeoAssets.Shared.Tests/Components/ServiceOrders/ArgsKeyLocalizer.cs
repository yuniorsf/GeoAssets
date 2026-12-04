using GeoAssets.Core.Localization;

namespace GeoAssets.Shared.Tests.Components.ServiceOrders;

/// <summary>
/// An <see cref="IJsonStringLocalizer"/> that answers every key with the key itself, followed by its format arguments in
/// brackets when it has any (<c>key[a, b]</c>), so a render shows which key it used and with what.
/// </summary>
internal sealed class ArgsKeyLocalizer : IJsonStringLocalizer
{
    public string this[string key] => key;

    public string GetString(string key, params object[] args) =>
        args is { Length: > 0 } ? $"{key}[{string.Join(", ", args)}]" : key;

    public event EventHandler LocalizationChanged { add { } remove { } }
}
