using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace TraceDesk.Core;

internal static class JournalMcp
{
    private const int FrameLimit = 4 * 1024 * 1024;
    internal static string AvaloniaPipeName(string profileDirectory)
    {
        string profile = Path.GetFullPath(profileDirectory);
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            return "TraceDesk-avalonia-mcp-" + identity.User!.Value + "-" + ProfileKey(profile.ToUpperInvariant());
        }
        return Path.Combine("/tmp", "tracedesk-mcp-" + ProfileKey(profile), "avalonia.sock");
    }

    private static string ProfileKey(string profile) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile)).AsSpan(0, 16));

    private static string DesktopPipeName
    {
        get
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            using var identity = WindowsIdentity.GetCurrent();
            return "TraceDesk-mcp-" + identity.User!.Value;
        }
    }

    internal static async Task ServeAvalonia(string profileDirectory,
        Func<McpRequest, CancellationToken, Task<McpReply>> dispatch, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        string pipe = AvaloniaPipeName(profileDirectory);
        // Unix named pipes can replace a stale socket. A second GUI using the same profile
        // must leave the active listener in place.
        using var lease = new FileStream(Path.Combine(profileDirectory, "mcp.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            string socketDirectory = Path.GetDirectoryName(pipe)!;
            var info = Directory.CreateDirectory(socketDirectory, ownerOnly);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 ||
                (File.GetUnixFileMode(socketDirectory) & ~ownerOnly) != 0)
                throw new IOException("Каталог сокета MCP должен быть доступен только текущему пользователю.");
        }
        await Serve(dispatch, stop, pipe);
    }

    internal static Task Serve(Func<McpRequest, CancellationToken, Task<McpReply>> dispatch, CancellationToken stop, string? pipeName = null)
        => Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Worker(dispatch, pipeName ?? DesktopPipeName, stop)));

    private static async Task Worker(Func<McpRequest, CancellationToken, Task<McpReply>> dispatch, string pipeName, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                deadline.CancelAfter(TimeSpan.FromSeconds(8));
                var request = await ReadFrame<McpRequest>(pipe, deadline.Token);
                var reply = await dispatch(request, deadline.Token);
                await WriteFrame(pipe, reply, deadline.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException or UnauthorizedAccessException)
            {
                if (!stop.IsCancellationRequested) await Task.Delay(50);
            }
        }
    }

    internal static async Task<McpReply> Call(McpRequest request, CancellationToken token, string? pipeName = null)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName ?? DesktopPipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(9));
        try
        {
            await pipe.ConnectAsync(deadline.Token);
            await WriteFrame(pipe, request, deadline.Token);
            return await ReadFrame<McpReply>(pipe, deadline.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException or UnauthorizedAccessException)
        { return McpReply.Error("TraceDesk недоступен или не ответил вовремя. Проверьте окно приложения."); }
    }

    private static async Task WriteFrame<T>(Stream stream, T value, CancellationToken token)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(value, McpReply.Json);
        if (body.Length > FrameLimit) throw new IOException("Сообщение MCP слишком велико.");
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, body.Length);
        await stream.WriteAsync(length, token);
        await stream.WriteAsync(body, token);
    }

    private static async Task<T> ReadFrame<T>(Stream stream, CancellationToken token)
    {
        byte[] length = new byte[4];
        await stream.ReadExactlyAsync(length, token);
        int size = BinaryPrimitives.ReadInt32LittleEndian(length);
        if (size is <= 0 or > FrameLimit) throw new IOException("Неверная длина сообщения MCP.");
        byte[] body = new byte[size];
        await stream.ReadExactlyAsync(body, token);
        return JsonSerializer.Deserialize<T>(body, McpReply.Json) ?? throw new JsonException();
    }

    internal static async Task RunStdio(string? pipeName = null)
    {
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        while (await input.ReadLineAsync() is { } line)
        {
            object? id = null;
            object reply;
            try
            {
                using var message = JsonDocument.Parse(line);
                var root = message.RootElement;
                if (!root.TryGetProperty("id", out var ident)) continue;
                id = ident.Clone();
                string? method = root.GetProperty("method").GetString();
                object result;
                switch (method)
                {
                    case "initialize":
                        result = new { protocolVersion = "2025-06-18", capabilities = new { tools = new { } },
                            serverInfo = new { name = "TraceDesk", version = "1.1" } };
                        break;
                    case "ping": result = new { }; break;
                    case "tools/list": result = new { tools = McpTool.All }; break;
                    case "tools/call":
                        var parameters = root.GetProperty("params");
                        string name = parameters.GetProperty("name").GetString() ?? "";
                        if (!McpTool.All.Any(tool => tool.Name == name)) throw new ArgumentException("Неизвестный инструмент MCP.");
                        var arguments = parameters.TryGetProperty("arguments", out var args) ? args : JsonSerializer.SerializeToElement(new { });
                        var response = await Call(new(name, arguments), CancellationToken.None, pipeName);
                        result = new
                        {
                            isError = response.IsError,
                            content = new[] { new { type = "text", text = response.Data.GetRawText() } },
                            structuredContent = response.Data
                        };
                        break;
                    default:
                        await output.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Method not found" } }));
                        continue;
                }
                reply = new { jsonrpc = "2.0", id, result };
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
            {
                reply = new { jsonrpc = "2.0", id, error = new { code = ex is JsonException ? -32700 : -32602, message = ex.Message } };
            }
            await output.WriteLineAsync(JsonSerializer.Serialize(reply, McpReply.Json));
        }
    }
}
