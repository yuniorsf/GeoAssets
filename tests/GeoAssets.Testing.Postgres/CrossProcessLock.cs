namespace GeoAssets.Testing.Postgres;

/// <summary>
/// An exclusive lock shared by the processes of one machine: a file in the temp directory opened with
/// <see cref="FileShare.None"/> (an <c>flock</c> on Unix), released when disposed or when the process dies.
/// </summary>
internal sealed class CrossProcessLock : IAsyncDisposable
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);

    private readonly FileStream _file;

    private CrossProcessLock(FileStream file) => _file = file;

    public static async Task<CrossProcessLock> AcquireAsync(string name, TimeSpan timeout)
    {
        var path = Path.Combine(Path.GetTempPath(), name);
        using var expiry = new CancellationTokenSource(timeout);
        while (true)
        {
            try
            {
                return new CrossProcessLock(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException) when (!expiry.IsCancellationRequested)
            {
                await Task.Delay(RetryDelay, TimeProvider.System, CancellationToken.None);
            }
        }
    }

    public ValueTask DisposeAsync() => _file.DisposeAsync();
}
