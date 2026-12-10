using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace TraceDesk.Core;

internal static class WindowsClientApplication
{
    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetExtendedTcpTable([Out] byte[] table, ref int size, bool sort,
        int addressFamily, int tableClass, uint reserved);

    internal static string? Resolve(Socket socket)
    {
        if (!OperatingSystem.IsWindows() || socket.RemoteEndPoint is not IPEndPoint client ||
            socket.LocalEndPoint is not IPEndPoint proxy || !IPAddress.IsLoopback(client.Address)) return null;

        // Offsets in MIB_TCPROW_OWNER_PID and MIB_TCP6ROW_OWNER_PID.
        // Addresses and the first two bytes of each port are in network byte order.
        bool ipv6 = client.AddressFamily == AddressFamily.InterNetworkV6;
        int rowSize = ipv6 ? 56 : 24;
        int localAddress = ipv6 ? 0 : 4;
        int localPort = ipv6 ? 20 : 8;
        int remoteAddress = ipv6 ? 24 : 12;
        int remotePort = ipv6 ? 44 : 16;
        int ownerPid = ipv6 ? 52 : 20;
        Span<byte> clientBytes = stackalloc byte[16];
        Span<byte> proxyBytes = stackalloc byte[16];
        client.Address.TryWriteBytes(clientBytes, out int addressSize);
        proxy.Address.TryWriteBytes(proxyBytes, out _);
        const int ownerPidConnections = 4;
        int size = 16 * 1024;
        for (int attempt = 0; attempt < 3 && size is > 0 and <= 16 * 1024 * 1024; attempt++)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(size);
            try
            {
                uint result = GetExtendedTcpTable(buffer, ref size, false, (int)client.AddressFamily, ownerPidConnections, 0);
                if (result == 122) continue; // ERROR_INSUFFICIENT_BUFFER supplies the required size.
                if (result != 0 || size < sizeof(int) || size > buffer.Length) return null;
                int count = BitConverter.ToInt32(buffer);
                var rows = buffer.AsSpan(sizeof(int), size - sizeof(int));
                if (count < 0 || count > rows.Length / rowSize) return null;
                for (int i = 0; i < count; i++)
                {
                    var row = rows.Slice(i * rowSize, rowSize);
                    // Match the client side. The reversed tuple belongs to the proxy itself.
                    if (BinaryPrimitives.ReadUInt16BigEndian(row[localPort..]) != client.Port ||
                        BinaryPrimitives.ReadUInt16BigEndian(row[remotePort..]) != proxy.Port ||
                        !row.Slice(localAddress, addressSize).SequenceEqual(clientBytes[..addressSize]) ||
                        !row.Slice(remoteAddress, addressSize).SequenceEqual(proxyBytes[..addressSize])) continue;
                    int pid = BinaryPrimitives.ReadInt32LittleEndian(row[ownerPid..]);
                    if (pid == 0) continue;
                    try
                    {
                        using var process = Process.GetProcessById(pid);
                        return process.ProcessName;
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
                    { return null; }
                }
                return null;
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
        return null;
    }
}
