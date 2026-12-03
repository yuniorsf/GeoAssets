using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace GeoAssets.Testing.Postgres;

/// <summary>
/// A database built once per server — migrations applied, roles granted, reference data seeded — that tests copy with
/// <c>CREATE DATABASE … TEMPLATE</c> (milliseconds) instead of building their own. Its name carries a fingerprint of the
/// assemblies that shape it (each one's MVID, which a deterministic build changes only with its content): the assemblies of
/// <c>schemaSources</c> and the one declaring <c>build</c>. A changed migration therefore gets a new template, and a reused
/// container keeps serving an unchanged one across runs without building it again.
/// </summary>
public sealed class DatabaseTemplate
{
    private const int MaxKeyLength = 32;

    /// <param name="key">What the template holds, e.g. <c>server-kernel</c>: letters, digits, <c>-</c> or <c>_</c>.</param>
    /// <param name="build">Builds the template over the connection string of its (empty, unpooled) database.</param>
    /// <param name="schemaSources">Types of the assemblies whose content shapes the template — contexts, migrations assemblies.</param>
    public DatabaseTemplate(string key, Func<string, Task> build, params Type[] schemaSources)
        : this(key, build, (schemaSources ?? throw new ArgumentNullException(nameof(schemaSources))).Select(t => t.Assembly))
    {
    }

    /// <param name="key">What the template holds, e.g. <c>server-kernel</c>: letters, digits, <c>-</c> or <c>_</c>.</param>
    /// <param name="build">Builds the template over the connection string of its (empty, unpooled) database.</param>
    /// <param name="schemaAssemblies">The assemblies whose content shapes the template — e.g. a migrations assembly with no public type.</param>
    public DatabaseTemplate(string key, Func<string, Task> build, IEnumerable<Assembly> schemaAssemblies)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(build);
        ArgumentNullException.ThrowIfNull(schemaAssemblies);
        if (key.Length > MaxKeyLength || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new ArgumentException($"A template key is at most {MaxKeyLength} letters, digits, '-' or '_': '{key}'.", nameof(key));

        Key = key;
        Build = build;
        Fingerprint = FingerprintOf(key, schemaAssemblies.Append(build.Method.DeclaringType?.Assembly));
        DatabaseName = $"tpl_{key.Replace('-', '_')}_{Fingerprint[..12]}";
    }

    /// <summary>What the template holds.</summary>
    public string Key { get; }

    /// <summary>The hash of <see cref="Key"/> and the MVIDs of the assemblies that shape the template.</summary>
    public string Fingerprint { get; }

    /// <summary>The template database's name on the server.</summary>
    public string DatabaseName { get; }

    internal Func<string, Task> Build { get; }

    private static string FingerprintOf(string key, IEnumerable<Assembly?> assemblies)
    {
        var text = new StringBuilder(key);
        foreach (var assembly in assemblies.OfType<Assembly>().Distinct().OrderBy(a => a.FullName, StringComparer.Ordinal))
            text.Append('|').Append(assembly.GetName().Name).Append(':').Append(assembly.ManifestModule.ModuleVersionId.ToString("N", CultureInfo.InvariantCulture));

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
