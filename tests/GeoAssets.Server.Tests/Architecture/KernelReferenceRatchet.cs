using System.Reflection;

namespace GeoAssets.Server.Tests.Architecture;

/// <summary>
/// Kernel reference ratchet (XD01-352, ADR-001 invariant I1 / smell O): no <c>GeoAssets.Server</c> type may
/// reference a provider, domain or vertical namespace unless it is on <see cref="Allowlist"/>, and the allowlist
/// may only shrink — an entry whose owner no longer violates fails the build until it is removed. The kernel assembly
/// references no vertical assembly at all (<see cref="ForbiddenAssemblyPrefixes"/>).
/// </summary>
internal static class KernelReferenceRatchet
{
    public static IReadOnlyList<string> ForbiddenNamespacePrefixes { get; } =
    [
        "GeoAssets.Provider",
        "GeoAssets.Domain",
        "GeoAssets.IpBilling",
        "GeoAssets.NeutralOperator",
        "GeoAssets.Core.Bdgd",
        "GeoAssets.FieldService.Contractors",
        "GeoAssets.Integrations.Erp",
        "GeoAssets.FieldService.FieldWork",
        "GeoAssets.FieldService.Infrastructure",
        "GeoAssets.Integrations.Scada",
        "GeoAssets.Workflow.SlaGuard",
    ];

    /// <summary>
    /// The vertical assemblies (by name prefix) the kernel assembly may not reach at all — not even from its
    /// <see cref="ModuleQuarantineNamespace"/>, directly or through another GeoAssets assembly it references: the IP-billing
    /// vertical and SlaGuard since XD01-385, the NeutralOperator vertical since XD01-404 removed its kernel-hosted module.
    /// </summary>
    public static IReadOnlyList<string> ForbiddenAssemblyPrefixes { get; } =
    [
        "GeoAssets.IpBilling",
        "GeoAssets.NeutralOperator",
        "GeoAssets.Workflow.SlaGuard",
    ];

    /// <summary>
    /// The GeoAssets assemblies <paramref name="kernel"/> references, transitively, whose name starts with one of
    /// <see cref="ForbiddenAssemblyPrefixes"/>; empty when it reaches none.
    /// </summary>
    public static IReadOnlyList<string> FindForbiddenAssemblyReferences(Assembly kernel)
    {
        ArgumentNullException.ThrowIfNull(kernel);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<AssemblyName>([kernel.GetName()]);
        while (pending.Count > 0)
        {
            var name = pending.Dequeue();
            if (!seen.Add(name.Name!) || IsForbiddenAssembly(name.Name!)) continue;

            foreach (var reference in Assembly.Load(name).GetReferencedAssemblies().Where(r => r.Name!.StartsWith("GeoAssets.", StringComparison.Ordinal)))
                pending.Enqueue(reference);
        }

        return [.. seen.Where(IsForbiddenAssembly).Order(StringComparer.Ordinal)];
    }

    private static bool IsForbiddenAssembly(string name) =>
        ForbiddenAssemblyPrefixes.Any(prefix => IsInNamespace(name, prefix));

    /// <summary>
    /// The ADR-001 Phase 1 quarantine (<c>apps/GeoAssets.Server/Modules/</c>): vertical modules hosted in the Server
    /// assembly until Phase 7 lifts them out. Types in it are not kernel types, so moving an offender into a module
    /// removes its allowlist entry instead of renaming it.
    /// </summary>
    public const string ModuleQuarantineNamespace = "GeoAssets.Server.Modules";

    /// <summary>
    /// Today's offenders, keyed by top-level type full name, each annotated with the epic that removes it from the
    /// kernel (by deleting it, moving it into the module quarantine, or replacing the reference with a port).
    /// Remove an entry in the same change that eliminates its violation. Never add one.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Allowlist { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
        };

    public static bool IsKernelType(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        return IsKernelNamespace(type.Namespace);
    }

    public static bool IsKernelNamespace(string? ns) => !IsInNamespace(ns, ModuleQuarantineNamespace);

    public static bool IsForbidden(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        return ForbiddenNamespacePrefixes.Any(prefix => IsInNamespace(type.Namespace, prefix));
    }

    private static bool IsInNamespace(string? ns, string prefix) =>
        ns is not null
        && (string.Equals(ns, prefix, StringComparison.Ordinal)
            || ns.StartsWith(prefix + ".", StringComparison.Ordinal));

    public static KernelRatchetResult Evaluate(
        IReadOnlyDictionary<string, IReadOnlySet<string>> violations,
        IReadOnlyDictionary<string, string> allowlist)
    {
        ArgumentNullException.ThrowIfNull(violations);
        ArgumentNullException.ThrowIfNull(allowlist);

        var newOffenders = violations.Keys
            .Where(owner => !allowlist.ContainsKey(owner))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var stale = allowlist.Keys
            .Where(owner => !violations.ContainsKey(owner))
            .Order(StringComparer.Ordinal)
            .ToArray();

        return new KernelRatchetResult(newOffenders, stale);
    }
}
