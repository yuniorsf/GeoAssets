using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace GeoAssets.Testing.Postgres;

/// <summary>
/// The test process that created a database, written into the database's name (<c>gt{pid}x{start}_…</c>, start in base 36
/// Unix seconds), so the first process on a reused server drops the databases of processes that are gone — and never one a
/// running process still uses.
/// </summary>
internal static partial class DatabaseOwner
{
    private const string Digits = "0123456789abcdefghijklmnopqrstuvwxyz";

    public static string Current { get; } = TagOf(Environment.ProcessId, StartOf(Environment.ProcessId) ?? 0);

    public static bool IsOwnedByDeadProcess(string databaseName)
    {
        var match = OwnedName().Match(databaseName);
        if (!match.Success) return false;

        var pid = int.Parse(match.Groups["pid"].Value, CultureInfo.InvariantCulture);
        var start = StartOf(pid);
        return start is null || !string.Equals(TagOf(pid, start.Value), "gt" + match.Groups["pid"].Value + "x" + match.Groups["start"].Value, StringComparison.Ordinal);
    }

    public static bool IsOwnedName(string databaseName) => OwnedName().IsMatch(databaseName);

    private static string TagOf(int pid, long start) => $"gt{pid.ToString(CultureInfo.InvariantCulture)}x{Base36(start)}";

    private static long? StartOf(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return new DateTimeOffset(process.StartTime.ToUniversalTime()).ToUnixTimeSeconds();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    private static string Base36(long value)
    {
        if (value <= 0) return "0";

        var digits = new Stack<char>();
        for (; value > 0; value /= 36) digits.Push(Digits[(int)(value % 36)]);
        return new string([.. digits]);
    }

    [GeneratedRegex("^gt(?<pid>[0-9]+)x(?<start>[0-9a-z]+)_", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OwnedName();
}
