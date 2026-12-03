using DiffEngine;
using VerifyTests;

namespace GeoAssets.Gateway.Tests.Contracts;

/// <summary>
/// XD01-528: the Verify settings of the gateway's contract snapshots — committed under <c>Contracts/Snapshots/</c> as
/// <c>*.verified.txt</c>; a mismatch writes a git-ignored <c>*.received.txt</c> beside it and fails. Nothing is ever
/// accepted automatically, and no diff tool is launched (agents and CI run headless): review the received file and, only for
/// an intended contract change the backends and clients agree on, replace the verified one with it.
/// </summary>
internal static class ContractSnapshots
{
    static ContractSnapshots() => DiffRunner.Disabled = true;

    public static VerifySettings Settings()
    {
        var settings = new VerifySettings();
        settings.UseDirectory("Snapshots");
        settings.DontIgnoreEmptyCollections();
        return settings;
    }
}
