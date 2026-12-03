using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace TraceDesk.Core;

public sealed record ProxyProfile(int Flags, string Server, string Bypass);
public interface IUserProxySettings
{
    ProxyProfile Read();
    void Write(ProxyProfile state);
}

/// <summary>Owns changes to WinINet's current-user LAN proxy, with a durable recovery journal.</summary>
public sealed class WindowsProxy
{
    private sealed record Recovery(ProxyProfile Original, ProxyProfile Applied);
    private readonly string journal;
    private readonly IUserProxySettings settings;
    private readonly object gate = new();
    public bool EnabledThisRun { get; private set; }

    public WindowsProxy(string directory, IUserProxySettings? settings = null)
    {
        journal = Path.Combine(directory, "proxy-recovery.json");
        this.settings = settings ?? new WinInetSettings();
    }

    public bool HasRecovery => File.Exists(journal);

    public void Enable(int port)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        lock (gate)
        {
            if (HasRecovery) throw new InvalidOperationException("Сначала восстановите предыдущие настройки прокси.");
            var original = settings.Read();
            var applied = new ProxyProfile(3, $"127.0.0.1:{port}", "");
            Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
            var temporary = journal + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(new Recovery(original, applied)));
                File.Move(temporary, journal);
            }
            finally { File.Delete(temporary); }
            settings.Write(applied);
            EnabledThisRun = true;
        }
    }

    /// <returns>True if this instance's settings were present and restored.</returns>
    public bool Restore()
    {
        lock (gate)
        {
            if (!HasRecovery) return false;
            var snapshot = JsonSerializer.Deserialize<Recovery>(File.ReadAllText(journal)) ?? throw new InvalidDataException("Повреждён файл восстановления.");
            var owns = settings.Read() == snapshot.Applied;
            if (owns) settings.Write(snapshot.Original);
            File.Delete(journal);
            EnabledThisRun = false;
            return owns;
        }
    }

    internal sealed class WinInetSettings : IUserProxySettings
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Option { public int Id; public OptionValue Value; }
        [StructLayout(LayoutKind.Explicit)]
        private struct OptionValue
        {
            [FieldOffset(0)] public int Number;
            [FieldOffset(0)] public IntPtr String;
            [FieldOffset(0)] private long fileTime;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct OptionList
        {
            public int Size;
            public IntPtr Connection;
            public int Count;
            public int Error;
            public IntPtr Options;
        }
        [DllImport("wininet.dll", EntryPoint = "InternetQueryOptionW", SetLastError = true)]
        private static extern bool Query(IntPtr handle, int option, ref OptionList list, ref int size);
        [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
        private static extern bool Set(IntPtr handle, int option, ref OptionList list, int size);
        [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
        private static extern bool Notify(IntPtr handle, int option, IntPtr buffer, int size);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr address);

        public ProxyProfile Read() => Configure(null);
        public void Write(ProxyProfile state) => Configure(state);

        private static ProxyProfile Configure(ProxyProfile? state)
        {
            var itemSize = Marshal.SizeOf<Option>();
            var list = new OptionList { Size = Marshal.SizeOf<OptionList>(), Count = 3, Options = Marshal.AllocHGlobal(3 * itemSize) };
            var values = new Option[3];
            try
            {
                // Read INTERNET_PER_CONN_FLAGS_UI, and restore with INTERNET_PER_CONN_FLAGS.
                values[0] = new Option { Id = state is null ? 10 : 1, Value = new OptionValue { Number = state?.Flags ?? 0 } };
                values[1] = new Option { Id = 2, Value = new OptionValue { String = Marshal.StringToHGlobalUni(state?.Server) } };
                values[2] = new Option { Id = 3, Value = new OptionValue { String = Marshal.StringToHGlobalUni(state?.Bypass) } };
                for (var i = 0; i < values.Length; i++) Marshal.StructureToPtr(values[i], list.Options + i * itemSize, false);
                if (state is not null)
                {
                    if (!Set(0, 75, ref list, list.Size)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    Notify(0, 39, 0, 0);
                    Notify(0, 37, 0, 0);
                    return state;
                }
                var size = list.Size;
                if (!Query(0, 75, ref list, ref size)) throw new Win32Exception(Marshal.GetLastWin32Error());
                for (var i = 0; i < values.Length; i++) values[i] = Marshal.PtrToStructure<Option>(list.Options + i * itemSize);
                return new ProxyProfile(values[0].Value.Number, Marshal.PtrToStringUni(values[1].Value.String) ?? "", Marshal.PtrToStringUni(values[2].Value.String) ?? "");
            }
            finally
            {
                foreach (var item in values.Skip(1))
                    if (item.Value.String != 0)
                    {
                        if (state is null) GlobalFree(item.Value.String);
                        else Marshal.FreeHGlobal(item.Value.String);
                    }
                Marshal.FreeHGlobal(list.Options);
            }
        }
    }
}
