using System.ComponentModel;
using System.Text;

namespace TraceDesk.Core;

public sealed record SocketMessage(DateTimeOffset Time, string Direction, string Kind, ulong Size, byte[] Preview, string Detail = "")
{
    internal static string KindOf(int opcode) => opcode switch
    {
        0 => "continuation", 1 => "text", 2 => "binary", 8 => "close", 9 => "ping", 10 => "pong", _ => $"opcode {opcode}"
    };
    public string Clock => Time.ToLocalTime().ToString("HH:mm:ss.fff");
    public string Sample => Preview.Length == 0 ? EmptyPreviewSample : Kind == "text"
        ? Encoding.UTF8.GetString(Preview, 0, Math.Min(160, Preview.Length)).ReplaceLineEndings(" ")
        : $"{PayloadMetadata} · {Convert.ToHexString(Preview.AsSpan(0, Math.Min(32, Preview.Length)))}";
    public string Content => Preview.Length == 0
        ? (Kind == "disconnect" ? Detail : $"{PayloadMetadata}{Environment.NewLine}{EmptyPreviewReason}")
        : Kind == "text" ? Encoding.UTF8.GetString(Preview) : Convert.ToHexString(Preview);

    private string PayloadMetadata => $"{Kind} · {Size:N0} Б";
    private string EmptyPreviewSample => Kind == "disconnect" ? Detail :
        Size == 0 ? PayloadMetadata : $"{PayloadMetadata} · Содержимое не сохранено";
    private string EmptyPreviewReason => Detail switch
    {
        "Доступны метаданные" => Kind switch
        {
            "ping" or "pong" or "close" => "При этом захвате содержимое служебных кадров не сохранялось.",
            "binary" => "При этом захвате предпросмотр двоичных сообщений был выключен.",
            "text" => "При этом захвате текст вне JSON мог быть пропущен. Для некорректного JSON предпросмотр недоступен.",
            _ => "В журнале сохранены только сведения о кадре."
        },
        "" => Size == 0 ? "Пустое сообщение" : "Содержимое отсутствует в журнале.",
        _ => Detail
    };
    internal long Cost => Preview.Length + 256L;
}

public enum SocketConnectionState { Unknown, Open, Closed }

public sealed class SocketHistory : INotifyPropertyChanged
{
    private readonly Queue<SocketMessage> messages = new();
    private long bytes, total;
    private int connectionState;
    private readonly Func<long,(long Total, long Dropped, SocketMessage[] Messages)>? loadMessages;
    public SocketHistory() : this(SocketConnectionState.Unknown) { }
    internal SocketHistory(long dropped) : this() => total = dropped;
    internal SocketHistory(SocketConnectionState state) => connectionState = (int)state;
    internal SocketHistory(long total, Func<long,(long Total, long Dropped, SocketMessage[] Messages)> loadMessages,
        SocketConnectionState state) : this(state)
    {
        this.total = total;
        this.loadMessages = loadMessages;
    }
    public SocketConnectionState ConnectionState => (SocketConnectionState)Volatile.Read(ref connectionState);
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Close()
    {
        if (Interlocked.CompareExchange(ref connectionState, (int)SocketConnectionState.Closed,
            (int)SocketConnectionState.Open) == (int)SocketConnectionState.Open)
            PropertyChanged?.Invoke(this, new(nameof(ConnectionState)));
    }

    internal void SetDiskTotal(long value) => Interlocked.Exchange(ref total, value);
    internal bool HasChangesSince(long previousTotal) => Interlocked.Read(ref total) != previousTotal;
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
        if (!HasChangesSince(previousTotal)) return null;
        var snapshot = ReadDelta(-1);
        return snapshot is { } data ? (data.Total, data.Messages) : null;
    }

    public (long Total, long Dropped, SocketMessage[] Messages)? ReadDelta(long previousTotal)
    {
        if (loadMessages != null)
        {
            return HasChangesSince(previousTotal) ? loadMessages(previousTotal) : null;
        }
        lock (messages)
        {
            if (total == previousTotal) return null;
            long dropped = total - messages.Count;
            return (total, dropped, messages.Skip((int)Math.Clamp(previousTotal - dropped, 0, messages.Count)).ToArray());
        }
    }
}
