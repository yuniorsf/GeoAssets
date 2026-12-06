using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Providers;
using GeoAssets.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.Shared.Components.Providers;

public partial class ProviderConfigForm
{
    [Parameter, EditorRequired] public IProviderPlugin Plugin { get; set; } = null!;
    [Parameter, EditorRequired] public ProviderConfig Config { get; set; } = null!;

    // Only registered on MAUI (a browser <input type=file> never exposes a real filesystem path)
    // — resolved optionally via IServiceProvider, same defensive pattern as
    // ProviderPoolPanel.Session/ShapefileExporter, so this form still renders the plain
    // InputFile on Web rather than wiring to a service that isn't there.
    private INativeFilePicker? NativePicker => Services.GetService<INativeFilePicker>();

    // XD01-588: what was typed in an AcceptsUrl field's URL input, and why it was refused — the typed text stays shown
    // while a refused URL is kept out of the configuration.
    private readonly Dictionary<string, string> _urlText = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RemoteFileUrlProblem> _urlProblems = new(StringComparer.Ordinal);

    protected override void OnParametersSet()
    {
        foreach (var f in Plugin.ConfigFields.Where(f => f.DefaultValue is not null && !Config.Has(f.Key)))
            Config.Set(f.Key, f.DefaultValue!);
    }

    private string GetValue(ProviderConfigField f) =>
        Config.Get(f.Key, f.DefaultValue ?? string.Empty);

    private void SetValue(ProviderConfigField f, ChangeEventArgs e) =>
        Config.Set(f.Key, e.Value?.ToString() ?? string.Empty);

    private bool IsChecked(ProviderConfigField f) =>
        string.Equals(Config.Get(f.Key, f.DefaultValue ?? string.Empty), "true", StringComparison.Ordinal);

    private void SetChecked(ProviderConfigField f, ChangeEventArgs e) =>
        Config.Set(f.Key, (bool)(e.Value ?? false) ? "true" : "false");

    private async Task HandleFileAsync(InputFileChangeEventArgs ev, string key)
    {
        using var stream = ev.File.OpenReadStream(maxAllowedSize: 100 * 1024 * 1024);
        using var reader = new System.IO.StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        Config.Set(key + "_content", content);
        Config.Set(key + "_name", ev.File.Name);
    }

    private async Task HandleBinaryFileAsync(InputFileChangeEventArgs ev, string key)
    {
        using var stream = ev.File.OpenReadStream(maxAllowedSize: 100 * 1024 * 1024);
        using var ms = new System.IO.MemoryStream();
        await stream.CopyToAsync(ms);
        Config.Set(key + "_content", Convert.ToBase64String(ms.ToArray()));
        Config.Set(key + "_name", ev.File.Name);
        if (RemoteFileUrl.IsUrl(Config.Get(key + "_path")))
            Config.Set(key + "_path", string.Empty);
        ForgetUrl(key);
    }

    /// <summary>
    /// MAUI-only counterpart to <see cref="HandleBinaryFileAsync"/> — also captures the picked
    /// file's real full path under <c>&lt;key&gt;_path</c>, which survives into
    /// <see cref="ProviderConfig.ToReconnectValues"/> (unlike <c>_content</c>) so a plugin can
    /// reopen the file directly from disk on a later reconnect instead of requiring a re-pick. The
    /// picker offers the extensions the field declares in <see cref="ProviderConfigField.Accept"/>. A
    /// <see cref="ProviderConfigField.PathOnly"/> field (an offline <c>.pmtiles</c> pack, XD01-438) is picked for its
    /// path only and gets no <c>_content</c>, so a multi-gigabyte file is never read into memory here.
    /// </summary>
    private async Task PickNativeBinaryFileAsync(ProviderConfigField f)
    {
        var content = f.PathOnly ? NativeFilePickContent.PathOnly : NativeFilePickContent.Bytes;
        var result = await NativePicker!.PickBinaryFileAsync(f.GetAcceptedExtensions(), content);
        if (result is null) return;

        if (!f.PathOnly)
            Config.Set(f.Key + "_content", Convert.ToBase64String(result.Content));
        Config.Set(f.Key + "_name", result.FileName);
        Config.Set(f.Key + "_path", result.FullPath);
        ForgetUrl(f.Key);
    }

    private static bool AcceptsUrl(ProviderConfigField f) =>
        f is { Type: ProviderFieldType.BinaryFile, PathOnly: true, AcceptsUrl: true };

    private string UrlText(ProviderConfigField f)
    {
        if (_urlText.TryGetValue(f.Key, out var typed))
            return typed;

        var path = Config.Get(f.Key + "_path");
        return RemoteFileUrl.IsUrl(path) ? path : string.Empty;
    }

    private string? UrlProblemKey(ProviderConfigField f) =>
        _urlProblems.TryGetValue(f.Key, out var problem) ? ProviderConnectMessages.AddressProblemKey(problem) : null;

    /// <summary>
    /// An <see cref="ProviderConfigField.AcceptsUrl"/> field's typed URL (XD01-588), checked by Core's
    /// <see cref="RemoteFileUrl"/> — the rules the plugin reads it by: an accepted one becomes the field's path (a picked
    /// file's name and content are dropped), a refused one is shown with its reason and leaves the field without a file.
    /// Clearing the input drops only a URL, never a picked file.
    /// </summary>
    private void SetUrl(ProviderConfigField f, ChangeEventArgs e)
    {
        var text = (e.Value?.ToString() ?? string.Empty).Trim();
        var pathKey = f.Key + "_path";
        _urlProblems.Remove(f.Key);
        if (text.Length == 0)
        {
            _urlText.Remove(f.Key);
            if (RemoteFileUrl.IsUrl(Config.Get(pathKey)))
                Config.Set(pathKey, string.Empty);
            return;
        }

        _urlText[f.Key] = text;
        Clear(f.Key + "_content");
        Clear(f.Key + "_name");
        var problem = RemoteFileUrl.Check(text, out var url);
        if (problem != RemoteFileUrlProblem.None)
        {
            _urlProblems[f.Key] = problem;
            Clear(pathKey);
            return;
        }

        Config.Set(pathKey, url!.OriginalString);
    }

    /// <summary>A file was picked for <paramref name="key"/>: a URL typed before is no longer its file.</summary>
    private void ForgetUrl(string key)
    {
        _urlText.Remove(key);
        _urlProblems.Remove(key);
    }

    private void Clear(string key)
    {
        if (Config.Has(key))
            Config.Set(key, string.Empty);
    }
}
