using System.Text;

namespace TraceDesk.Core;

public sealed record SocketMessage(DateTimeOffset Time, string Direction, string Kind, ulong Size, byte[] Preview, string Detail = "")
{
    internal static string KindOf(int opcode) => opcode switch
    {
        0 => "continuation", 1 => "text", 2 => "binary", 8 => "close", 9 => "ping", 10 => "pong", _ => $"opcode {opcode}"
    };
    public string Clock => Time.ToLocalTime().ToString("HH:mm:ss.fff");
    public string Sample => Preview.Length == 0 ? Detail : Kind == "text"
        ? Encoding.UTF8.GetString(Preview, 0, Math.Min(160, Preview.Length)).ReplaceLineEndings(" ")
        : Convert.ToHexString(Preview.AsSpan(0, Math.Min(32, Preview.Length)));
    public string Content => Preview.Length == 0 ? Detail : Kind == "text" ? Encoding.UTF8.GetString(Preview) : Convert.ToHexString(Preview);
    internal long Cost => Preview.Length + 256L;
}

public sealed class SocketHistory
{
    private readonly Queue<SocketMessage> messages = new();
    private long bytes, total;
    private readonly Func<(long, SocketMessage[])>? loadMessages;
    public SocketHistory() { }
    internal SocketHistory(long total, Func<(long, SocketMessage[])> loadMessages)
    {
        this.total = total;
        this.loadMessages = loadMessages;
    }
    internal void SetDiskTotal(long value) => Interlocked.Exchange(ref total, value);
    internal long Bytes { get { lock (messages) return bytes; } }

    internal void Append(SocketMessage message)
    {
        lock (messages)
        {
            messages.Enqueue(message);
            bytes += message.Cost;
            total++;
            while (bytes > 4 * 1024 * 1024 || messages.Count > 10000)
                bytes -= messages.Dequeue().Cost;
        }
    }

    public (long Total, SocketMessage[] Messages)? ReadSince(long previousTotal)
    {
        if (loadMessages != null)
        {
            long count = Interlocked.Read(ref total);
            if (count == previousTotal) return null;
            return loadMessages();
        }
        lock (messages)
        {
            if (total == previousTotal) return null;
            return (total, messages.ToArray());
        }
    }
}
