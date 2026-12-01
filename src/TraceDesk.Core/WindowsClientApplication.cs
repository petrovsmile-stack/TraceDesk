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
    // MIB_TCPROW_OWNER_PID. Addresses and the low 16 bits of ports are in network byte order.
    [StructLayout(LayoutKind.Sequential)]
    private struct TcpOwnerRow
    {
        public uint State, LocalAddress, LocalPort, RemoteAddress, RemotePort, OwnerPid;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetExtendedTcpTable([Out] byte[] table, ref int size, bool sort,
        int addressFamily, int tableClass, uint reserved);

    internal static string? Resolve(Socket socket)
    {
        if (!OperatingSystem.IsWindows() || socket.RemoteEndPoint is not IPEndPoint client ||
            socket.LocalEndPoint is not IPEndPoint proxy || client.AddressFamily != AddressFamily.InterNetwork ||
            !IPAddress.IsLoopback(client.Address)) return null;

        uint clientAddress = BitConverter.ToUInt32(client.Address.GetAddressBytes());
        uint proxyAddress = BitConverter.ToUInt32(proxy.Address.GetAddressBytes());
        ushort clientPort = BinaryPrimitives.ReverseEndianness((ushort)client.Port);
        ushort proxyPort = BinaryPrimitives.ReverseEndianness((ushort)proxy.Port);
        const int ownerPidConnections = 4;
        int size = 16 * 1024;
        for (int attempt = 0; attempt < 3 && size is > 0 and <= 16 * 1024 * 1024; attempt++)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(size);
            try
            {
                size = buffer.Length;
                uint result = GetExtendedTcpTable(buffer, ref size, false, (int)AddressFamily.InterNetwork, ownerPidConnections, 0);
                if (result == 122) continue; // ERROR_INSUFFICIENT_BUFFER supplies the required size.
                if (result != 0 || size < sizeof(int) || size > buffer.Length) return null;
                int count = BitConverter.ToInt32(buffer);
                var rows = MemoryMarshal.Cast<byte, TcpOwnerRow>(buffer.AsSpan(sizeof(int), size - sizeof(int)));
                if (count < 0 || count > rows.Length) return null;
                foreach (var row in rows[..count])
                {
                    // Match the client side. The reversed tuple belongs to the proxy itself.
                    if (row.LocalAddress != clientAddress || row.LocalPort != clientPort ||
                        row.RemoteAddress != proxyAddress || row.RemotePort != proxyPort || row.OwnerPid == 0) continue;
                    try
                    {
                        using var process = Process.GetProcessById((int)row.OwnerPid);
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
