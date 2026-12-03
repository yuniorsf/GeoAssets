using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>
/// A loopback TCP front for <see cref="WireFault.ConnectionReset"/> (XD01-529) — WireMock.Net can't reset a connection.
/// Each accepted connection's request head is read; when its request line matches <c>reset</c> the connection is closed
/// with a zero linger, so the client gets a TCP RST instead of a response. Any other request is relayed to the upstream
/// WireMock server with <c>Connection: close</c> added, so the client opens a new connection — inspected again — for its
/// next request. The request lines it reset are kept in <see cref="ResetRequests"/>.
/// </summary>
internal sealed class ResettingFront : IAsyncDisposable
{
    private const int MaxHeadBytes = 64 * 1024;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Uri _upstream;
    private readonly Func<string, bool> _reset;
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentQueue<string> _resetRequests = new();
    private readonly Task _accepting;

    /// <param name="upstream">The WireMock server's URL.</param>
    /// <param name="reset">Whether a request line (e.g. <c>PUT /api/geoassets/features/p1 HTTP/1.1</c>) is reset.</param>
    public ResettingFront(string upstream, Func<string, bool> reset)
    {
        _upstream = new Uri(upstream);
        _reset = reset;
        _listener.Start();
        _accepting = AcceptAsync();
    }

    /// <summary>This front's base URL (no trailing slash).</summary>
    public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    /// <summary>The request lines whose connection was reset, in arrival order.</summary>
    public IReadOnlyCollection<string> ResetRequests => _resetRequests;

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _listener.Stop();
        _listener.Dispose();
        try
        {
            await _accepting;
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
        catch (SocketException)
        {
            // The listener was stopped under a pending accept.
        }

        _stopping.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            var client = await _listener.AcceptTcpClientAsync(_stopping.Token);
            _ = HandleAsync(client);
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var head = await ReadHeadAsync(stream, _stopping.Token);
                if (head is null) return;

                var text = Encoding.ASCII.GetString(head.Value.Head);
                var requestLine = text[..text.IndexOf("\r\n", StringComparison.Ordinal)];
                if (_reset(requestLine))
                {
                    _resetRequests.Enqueue(requestLine);
                    client.Client.LingerState = new LingerOption(enable: true, seconds: 0);
                    client.Client.Close();
                    return;
                }

                await RelayAsync(stream, text, head.Value.Body);
            }
            catch (IOException)
            {
                // The client went away.
            }
            catch (SocketException)
            {
                // The client or the upstream went away.
            }
            catch (OperationCanceledException)
            {
                // Stopping.
            }
        }
    }

    private async Task RelayAsync(NetworkStream client, string head, byte[] rest)
    {
        using var upstream = new TcpClient();
        await upstream.ConnectAsync(_upstream.Host, _upstream.Port, _stopping.Token);
        var upstreamStream = upstream.GetStream();

        var lines = head[..^4].Split("\r\n")
            .Where(line => !line.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase))
            .Append("Connection: close");
        await upstreamStream.WriteAsync(Encoding.ASCII.GetBytes(string.Join("\r\n", lines) + "\r\n\r\n"), _stopping.Token);
        await upstreamStream.WriteAsync(rest, _stopping.Token);

        // The request body (if any) is pumped while the response comes back; once the upstream closed after the response,
        // whatever the client still sends belongs to no request here.
        await Task.WhenAll(PumpAsync(client, upstreamStream, _stopping.Token), RelayResponseAsync(upstream, client, _stopping.Token));
    }

    private static async Task RelayResponseAsync(TcpClient upstream, NetworkStream client, CancellationToken ct)
    {
        try
        {
            await upstream.GetStream().CopyToAsync(client, ct);
        }
        finally
        {
            upstream.Client.Shutdown(SocketShutdown.Both);
            // The client sees the response end here too, whether or not it was length-delimited.
            client.Socket.Shutdown(SocketShutdown.Send);
        }
    }

    private static async Task PumpAsync(NetworkStream from, NetworkStream to, CancellationToken ct)
    {
        try
        {
            await from.CopyToAsync(to, ct);
        }
        catch (IOException)
        {
            // The upstream side is shut.
        }
        catch (ObjectDisposedException)
        {
            // The upstream side is shut.
        }
    }

    /// <summary>Reads up to the end of the request head; null when the client closed first.</summary>
    private static async Task<(byte[] Head, byte[] Body)?> ReadHeadAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxHeadBytes];
        var filled = 0;
        while (filled < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(filled), ct);
            if (read == 0) return null;
            filled += read;
            var end = buffer.AsSpan(0, filled).IndexOf("\r\n\r\n"u8);
            if (end >= 0)
                return (buffer[..(end + 4)], buffer[(end + 4)..filled]);
        }

        throw new IOException("The request head is larger than " + MaxHeadBytes + " bytes.");
    }
}
