using System.Diagnostics;
using System.Text;

namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>
/// <c>docker compose -p {project} -f {file} exec -T {service} …</c> against the running stack: read-only psql queries on its
/// databases, rpk on its broker, curl inside the observability container. The only way in besides the published ports
/// (Postgres, Redpanda and Tempo are reachable inside the stack's network only).
/// </summary>
internal sealed class ComposeCli(E2ESettings settings)
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Runs one read-only query on <paramref name="database"/> and returns its rows, each a list of the columns' texts
    /// (psql's unaligned, tuples-only output, unit separator between columns). The query is wrapped in a read-only
    /// transaction, so it cannot change the stack.
    /// </summary>
    public async Task<IReadOnlyList<IReadOnlyList<string>>> QueryAsync(string database, string sql, CancellationToken ct)
    {
        var output = await ExecAsync(
            "postgres",
            ["psql", "-U", "postgres", "-X", "-q", "-v", "ON_ERROR_STOP=1", "-d", database, "-A", "-t", "-F", "\u001f",
             "-c", "SET default_transaction_read_only = on", "-c", sql],
            standardInput: null,
            ct);

        return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => (IReadOnlyList<string>)line.Split('\u001f'))];
    }

    /// <summary>Runs <paramref name="arguments"/> in <paramref name="service"/>'s container and returns its standard output.</summary>
    public async Task<string> ExecAsync(string service, IReadOnlyList<string> arguments, string? standardInput, CancellationToken ct)
    {
        var start = new ProcessStartInfo("docker")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = standardInput is not null,
            UseShellExecute = false,
        };
        foreach (var argument in (string[])["compose", "-p", settings.ComposeProject, "-f", settings.ComposeFile, "exec", "-T", service])
            start.ArgumentList.Add(argument);
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start `docker compose`.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(CommandTimeout);

        if (standardInput is not null)
        {
            await process.StandardInput.WriteAsync(new StringBuilder(standardInput), timeout.Token);
            process.StandardInput.Close();
        }

        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"`docker compose exec {service} {string.Join(' ', arguments)}` exited {process.ExitCode}: {await stderr}");
        }

        return await stdout;
    }
}
