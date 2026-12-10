using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace TraceDesk.Core;

internal static class ClientApplication
{
    private static readonly SemaphoreSlim unixQueries = new(2);

    internal static async Task<string?> Resolve(Socket socket, CancellationToken token)
    {
        if (OperatingSystem.IsWindows()) return WindowsClientApplication.Resolve(socket);
        if (socket.RemoteEndPoint is not IPEndPoint client || socket.LocalEndPoint is not IPEndPoint proxy ||
            !IPAddress.IsLoopback(client.Address) ||
            !IPAddress.IsLoopback(proxy.Address) || !unixQueries.Wait(0)) return null;
        try
        {
            if (OperatingSystem.IsLinux())
                return await Task.Run(() => LinuxApplication(client, proxy, token), token).ConfigureAwait(false);
            if (OperatingSystem.IsMacOS())
                return await MacApplication(client, proxy, token).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
        finally { unixQueries.Release(); }
    }

    private static string? LinuxApplication(IPEndPoint client, IPEndPoint proxy, CancellationToken token)
    {
        static string ToProcEndpoint(IPEndPoint ep)
        {
            Span<byte> address = stackalloc byte[16];
            ep.Address.TryWriteBytes(address, out int length);
            var hex = new StringBuilder(length * 2 + 5);
            foreach (uint word in MemoryMarshal.Cast<byte, uint>(address[..length]))
                hex.Append(word.ToString("X8"));
            return hex.Append($":{ep.Port:X4}").ToString();
        }
        string local = ToProcEndpoint(client), remote = ToProcEndpoint(proxy);
        long start = Stopwatch.GetTimestamp();
        bool Expired() => token.IsCancellationRequested || Stopwatch.GetElapsedTime(start).TotalMilliseconds > 120;
        string? link = null;
        string table = client.AddressFamily == AddressFamily.InterNetworkV6 ? "/proc/net/tcp6" : "/proc/net/tcp";
        foreach (var line in File.ReadLines(table).Skip(1))
        {
            if (Expired()) return null;
            var columns = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length <= 9 || columns[1] != local || columns[2] != remote || columns[9] == "0") continue;
            link = $"socket:[{columns[9]}]";
            break;
        }
        if (link == null) return null;
        foreach (var process in Directory.EnumerateDirectories("/proc"))
        {
            if (Expired()) return null;
            if (!int.TryParse(Path.GetFileName(process), out _)) continue;
            try
            {
                foreach (var fd in Directory.EnumerateFileSystemEntries(Path.Combine(process, "fd")))
                {
                    if (Expired()) return null;
                    if (new FileInfo(fd).LinkTarget != link) continue;
                    string name = File.ReadAllText(Path.Combine(process, "comm")).Trim();
                    return name.Length == 0 ? null : name;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private static async Task<string?> MacApplication(IPEndPoint client, IPEndPoint proxy, CancellationToken token)
    {
        var options = new ProcessStartInfo("/usr/sbin/lsof")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        foreach (var argument in new[] { "-nP", "-w", "-a", "-u", Environment.UserName,
            $"-iTCP@{proxy}", "-Fpcn" }) options.ArgumentList.Add(argument);
        using var process = Process.Start(options);
        if (process == null) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(250));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var errors = process.StandardError.ReadToEndAsync(deadline.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(deadline.Token)).ConfigureAwait(false);
            var expected = $"{client}->{proxy}";
            string? name = null;
            foreach (var line in (await output.ConfigureAwait(false)).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line[0] == 'p') name = null;
                else if (line[0] == 'c') name = line[1..];
                else if (line[0] == 'n' && line.AsSpan(1).SequenceEqual(expected)) return name;
            }
            return null;
        }
        finally
        {
            if (!process.HasExited)
                try { process.Kill(); } catch (InvalidOperationException) { }
        }
    }
}
