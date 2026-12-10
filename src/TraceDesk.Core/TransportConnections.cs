using System.Net;
using System.Net.Sockets;

namespace TraceDesk.Core;

public sealed partial class ProxyTransport
{
    private static TcpListener? StartIPv6Loopback(int port)
    {
        if (!Socket.OSSupportsIPv6) return null;
        var listener = new TcpListener(IPAddress.IPv6Loopback, port);
        try
        {
            listener.Start();
            return listener;
        }
        catch (SocketException e) when (e.SocketErrorCode is SocketError.AddressNotAvailable or SocketError.AddressFamilyNotSupported)
        {
            listener.Stop();
            return null;
        }
        catch
        {
            listener.Stop();
            throw;
        }
    }

    private static bool IsLocalhost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("localhost.", StringComparison.OrdinalIgnoreCase);

    private static async ValueTask<Stream> ConnectUpstreamAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var socket = await ConnectToHostAsync(context.DnsEndPoint, token).ConfigureAwait(false);
        return new NetworkStream(socket, ownsSocket: true);
    }

    private static Task<Socket> ConnectToHostAsync(DnsEndPoint endpoint, CancellationToken token)
    {
        int port = endpoint.Port;
        if (!IsLocalhost(endpoint.Host)) return ConnectSocketAsync(endpoint, token);
        if (!Socket.OSSupportsIPv6) return ConnectSocketAsync(new IPEndPoint(IPAddress.Loopback, port), token);
        if (!Socket.OSSupportsIPv4) return ConnectSocketAsync(new IPEndPoint(IPAddress.IPv6Loopback, port), token);
        return ConnectLoopbackAsync(port, token);
    }

    private static async Task<Socket> ConnectLoopbackAsync(int port, CancellationToken token)
    {
        using var race = CancellationTokenSource.CreateLinkedTokenSource(token);
        var ipv4 = ConnectSocketAsync(new IPEndPoint(IPAddress.Loopback, port), race.Token);
        // Give IPv4 a short head start without waiting for a missing listener to time out.
        var headStart = Task.Delay(TimeSpan.FromMilliseconds(50), race.Token);
        if (await Task.WhenAny(ipv4, headStart).ConfigureAwait(false) == ipv4 && ipv4.IsCompletedSuccessfully)
        {
            race.Cancel();
            return await ipv4.ConfigureAwait(false);
        }

        var ipv6 = ConnectSocketAsync(new IPEndPoint(IPAddress.IPv6Loopback, port), race.Token);
        var first = await Task.WhenAny(ipv4, ipv6).ConfigureAwait(false);
        var second = first == ipv4 ? ipv6 : ipv4;
        Socket? selected = null;
        try
        {
            try { selected = await first.ConfigureAwait(false); }
            catch (SocketException) { selected = await second.ConfigureAwait(false); }
            return selected;
        }
        finally
        {
            race.Cancel();
            await DisposeUnusedConnectionAsync(ipv4, selected).ConfigureAwait(false);
            await DisposeUnusedConnectionAsync(ipv6, selected).ConfigureAwait(false);
        }
    }

    private static async Task DisposeUnusedConnectionAsync(Task<Socket> connection, Socket? selected)
    {
        try
        {
            var socket = await connection.ConfigureAwait(false);
            if (socket != selected) socket.Dispose();
        }
        catch (Exception) when (connection.IsFaulted || connection.IsCanceled)
        {
            // The chosen connection or the error is handled by the caller.
        }
    }

    private static async Task<Socket> ConnectSocketAsync(EndPoint endpoint, CancellationToken token)
    {
        var socket = endpoint is IPEndPoint ip
            ? new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            : new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.NoDelay = true;
            await socket.ConnectAsync(endpoint, token).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
