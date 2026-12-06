namespace GeoAssets.Core.Models;

/// <summary>
/// Describes one input field in a provider's configuration form.
/// The generic <c>ProviderConfigForm</c> component renders the appropriate
/// HTML element based on <see cref="Type"/>.
/// </summary>
public sealed record ProviderConfigField(
    string Key,
    string Label,
    ProviderFieldType Type = ProviderFieldType.Text,
    string Placeholder = "",
    bool Required = false,
    string? DefaultValue = null,
    /// <summary>Options list — only used when <see cref="Type"/> is <see cref="ProviderFieldType.Select"/>.</summary>
    IReadOnlyList<string>? Options = null,
    /// <summary>
    /// File accept filter, in the HTML <c>accept</c> attribute's comma-separated form
    /// (e.g. <c>.zip</c> or <c>.pmtiles,.mbtiles</c>) — only used when <see cref="Type"/> is
    /// <see cref="ProviderFieldType.File"/> or <see cref="ProviderFieldType.BinaryFile"/>.
    /// Defaults to <c>.geojson,.json</c> for <see cref="ProviderFieldType.File"/>; a
    /// <see cref="ProviderFieldType.BinaryFile"/> field without one accepts any file.
    /// </summary>
    string? Accept = null,
    /// <summary>
    /// <see cref="ProviderFieldType.BinaryFile"/> only (XD01-438): the picked file is referenced by its full path
    /// (<c>&lt;key&gt;_path</c>) and never read into the configuration (<c>&lt;key&gt;_content</c> stays unset) — for a file
    /// too large to hold in memory, such as an offline <c>.pmtiles</c> map pack. Needs a native file picker
    /// (<see cref="Interfaces.INativeFilePicker"/>, asked for <see cref="Interfaces.NativeFilePickContent.PathOnly"/>); a
    /// host without one (the browser) still reads the file into <c>_content</c>.
    /// </summary>
    bool PathOnly = false,
    /// <summary>
    /// A <see cref="PathOnly"/> <see cref="ProviderFieldType.BinaryFile"/> only (XD01-588): the file may also be named by
    /// its URL, typed in the form beside the file picker and kept as its path (<c>&lt;key&gt;_path</c>) for the plugin to
    /// read in place — an <c>https://</c> URL (<c>http://</c> on a loopback host) without credentials, the rules of
    /// <see cref="Providers.RemoteFileUrl"/>.
    /// </summary>
    bool AcceptsUrl = false)
{
    /// <summary>
    /// Whether <paramref name="config"/> has a value for this field: a file field's content (<c>&lt;key&gt;_content</c>)
    /// — or, for a <see cref="PathOnly"/> file, its path (<c>&lt;key&gt;_path</c>) — any other field's own key.
    /// </summary>
    public bool IsProvidedIn(ProviderConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (Type is not (ProviderFieldType.File or ProviderFieldType.BinaryFile))
            return config.Has(Key);

        return config.Has(Key + "_content")
               || (PathOnly && Type == ProviderFieldType.BinaryFile && config.Has(Key + "_path"));
    }

    /// <summary>
    /// The file extensions <see cref="Accept"/> declares, each with a leading dot and de-duplicated
    /// ignoring case, in declaration order — what a native file picker filters by
    /// (<see cref="Interfaces.INativeFilePicker.PickBinaryFileAsync"/>). MIME-type entries
    /// (<c>application/zip</c>, <c>image/*</c>) are skipped. Returns <c>null</c> when no extension is
    /// declared, meaning any file.
    /// </summary>
    public IReadOnlyList<string>? GetAcceptedExtensions()
    {
        if (string.IsNullOrWhiteSpace(Accept)) return null;

        var extensions = new List<string>();
        foreach (var entry in Accept.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (entry.Contains('/', StringComparison.Ordinal)) continue;

            var trimmed = entry.TrimStart('.');
            if (trimmed.Length == 0) continue;

            var extension = "." + trimmed;
            if (!extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) extensions.Add(extension);
        }

        return extensions.Count == 0 ? null : extensions;
    }
}
