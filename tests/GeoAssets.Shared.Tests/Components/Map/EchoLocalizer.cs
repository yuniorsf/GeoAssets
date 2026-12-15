using GeoAssets.Core.Localization;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>
/// XD01-687: a localizer answering each key itself, and a formatted one as <c>key(arg1|arg2)</c> — so a test reads which
/// text and which values the map tool bar asked for.
/// </summary>
internal sealed class EchoLocalizer : IJsonStringLocalizer
{
    public string this[string key] => key;

    public string GetString(string key, params object[] args) =>
        args.Length == 0 ? key : $"{key}({string.Join("|", args)})";

    public event EventHandler LocalizationChanged { add { } remove { } }
}
