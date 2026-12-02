using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace TraceDesk.Core;

internal sealed class MacSystemProxy : ISystemProxyPlatform
{
    private const string SystemConfiguration = "/System/Library/Frameworks/SystemConfiguration.framework/SystemConfiguration";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const uint Utf8 = 0x08000100;
    private const int NumberInt32 = 3;
    private static readonly (string Key, bool IsNumber)[] Keys =
    [
        ("HTTPEnable", true), ("HTTPProxy", false), ("HTTPPort", true),
        ("HTTPSEnable", true), ("HTTPSProxy", false), ("HTTPSPort", true),
        ("ProxyAutoConfigEnable", true), ("ProxyAutoDiscoveryEnable", true)
    ];

    public string Name => "macOS";

    public IReadOnlyList<SystemProxyTarget> Targets()
    {
        using var preferences = Open();
        using var set = Required(SCNetworkSetCopyCurrent(preferences.Pointer), "Не удалось прочитать сетевую конфигурацию macOS.");
        using var services = Required(SCNetworkSetCopyServices(set.Pointer), "Не удалось прочитать сетевые службы macOS.");
        string? primary = PrimaryService("IPv4") ?? PrimaryService("IPv6");
        var result = new List<SystemProxyTarget>();
        for (nint index = 0; index < CFArrayGetCount(services.Pointer); index++)
        {
            nint service = CFArrayGetValueAtIndex(services.Pointer, index);
            if (!SCNetworkServiceGetEnabled(service)) continue;
            string? id = ReadString(SCNetworkServiceGetServiceID(service));
            string? name = ReadString(SCNetworkServiceGetName(service));
            if (id != null && name != null) result.Add(new(id, name));
        }
        return result.OrderByDescending(item => item.Id == primary).ThenBy(item => item.Name, StringComparer.CurrentCulture).ToArray();
    }

    private static string? PrimaryService(string family)
    {
        using var path = String("State:/Network/Global/" + family);
        using var entry = new CfObject(SCDynamicStoreCopyValue(0, path.Pointer));
        if (entry.Pointer == 0) return null;
        using var key = String("PrimaryService");
        return ReadString(CFDictionaryGetValue(entry.Pointer, key.Pointer));
    }

    public Dictionary<string, string?> Read(string target)
    {
        using var preferences = Open();
        using var service = Service(preferences.Pointer, target);
        using var type = String("Proxies");
        using var protocol = new CfObject(SCNetworkServiceCopyProtocol(service.Pointer, type.Pointer));
        return ReadConfiguration(protocol.Pointer == 0 ? 0 : SCNetworkProtocolGetConfiguration(protocol.Pointer));
    }

    public Dictionary<string, string?> ForListener(int port) => new()
    {
        ["HTTPEnable"] = "1", ["HTTPProxy"] = "127.0.0.1", ["HTTPPort"] = port.ToString(CultureInfo.InvariantCulture),
        ["HTTPSEnable"] = "1", ["HTTPSProxy"] = "127.0.0.1", ["HTTPSPort"] = port.ToString(CultureInfo.InvariantCulture),
        ["ProxyAutoConfigEnable"] = "0", ["ProxyAutoDiscoveryEnable"] = "0"
    };

    public bool TryWrite(string target, Dictionary<string, string?> expected, Dictionary<string, string?> values)
    {
        if (AuthorizationCreate(0, 0, 0, out nint authorization) != 0)
            throw new InvalidOperationException("macOS не разрешила открыть сеанс изменения сетевых настроек.");
        try
        {
            using var preferences = Open(authorization);
            // A nonblocking lock avoids waiting indefinitely on another network settings window.
            if (!SCPreferencesLock(preferences.Pointer, false)) throw Failure("Не удалось получить доступ к сетевым настройкам macOS.");
            try { return Apply(preferences.Pointer, target, expected, values); }
            finally { SCPreferencesUnlock(preferences.Pointer); }
        }
        finally { AuthorizationFree(authorization, 0); }
    }

    private static bool Apply(nint preferences, string target, Dictionary<string, string?> expected, Dictionary<string, string?> values)
    {
        SCPreferencesSynchronize(preferences);
        using var service = Service(preferences, target);
        using var type = String("Proxies");
        using var existing = new CfObject(SCNetworkServiceCopyProtocol(service.Pointer, type.Pointer));
        nint config = existing.Pointer == 0 ? 0 : SCNetworkProtocolGetConfiguration(existing.Pointer);
        if (!SystemProxyConnection.Equal(ReadConfiguration(config), expected)) return false;
        using var current = existing.Pointer == 0 ? AddProtocol(service.Pointer, type.Pointer) : null;
        nint protocol = current?.Pointer ?? existing.Pointer;
        using var updated = config == 0 ? EmptyDictionary() :
            Required(CFDictionaryCreateMutableCopy(0, 0, config), "Не удалось подготовить копию настроек прокси.");
        foreach (var (name, number) in Keys)
        {
            if (expected[name] == values[name]) continue;
            using var key = String(name);
            if (values[name] is not { } value)
                CFDictionaryRemoveValue(updated.Pointer, key.Pointer);
            else
            {
                using var item = number ? Number(value) : String(value);
                CFDictionarySetValue(updated.Pointer, key.Pointer, item.Pointer);
            }
        }
        if (!SCNetworkProtocolSetConfiguration(protocol, updated.Pointer) ||
            !SCPreferencesCommitChanges(preferences) || !SCPreferencesApplyChanges(preferences))
            throw Failure("Не удалось применить настройки прокси macOS.");
        return true;
    }

    private static CfObject AddProtocol(nint service, nint type)
    {
        if (!SCNetworkServiceAddProtocolType(service, type))
            throw Failure("Не удалось создать настройки прокси для выбранной сетевой службы.");
        return Required(SCNetworkServiceCopyProtocol(service, type), "Не удалось открыть настройки прокси.");
    }

    private static Dictionary<string, string?> ReadConfiguration(nint contents)
    {
        var result = new Dictionary<string, string?>();
        foreach (var (name, number) in Keys)
        {
            using var key = String(name);
            nint value = contents == 0 ? 0 : CFDictionaryGetValue(contents, key.Pointer);
            if (value == 0) result.Add(name, null);
            else if (!number) result.Add(name, ReadString(value));
            else if (CFGetTypeID(value) == CFNumberGetTypeID() && CFNumberGetValue(value, NumberInt32, out int integer))
                result.Add(name, integer.ToString(CultureInfo.InvariantCulture));
            else throw new InvalidDataException("Сетевые настройки macOS содержат неизвестный формат.");
        }
        return result;
    }

    private static CfObject Open(nint authorization = 0)
    {
        using var name = String("TraceDesk");
        nint preferences = authorization == 0
            ? SCPreferencesCreate(0, name.Pointer, 0)
            : SCPreferencesCreateWithAuthorization(0, name.Pointer, 0, authorization);
        return Required(preferences, "Не удалось прочитать сетевые настройки macOS.");
    }

    private static CfObject Service(nint preferences, string id)
    {
        using var value = String(id);
        return Required(SCNetworkServiceCopy(preferences, value.Pointer), "Сетевая служба macOS больше недоступна.");
    }

    private static CfObject String(string value) =>
        Required(CFStringCreateWithCString(0, value, Utf8), "Не удалось подготовить строку сетевых настроек.");

    private static CfObject Number(string value)
    {
        int number = int.Parse(value, CultureInfo.InvariantCulture);
        return Required(CFNumberCreate(0, NumberInt32, ref number), "Не удалось подготовить значение сетевых настроек.");
    }

    private static string? ReadString(nint value)
    {
        if (value == 0) return null;
        if (CFGetTypeID(value) != CFStringGetTypeID())
            throw new InvalidDataException("Сетевые настройки macOS содержат неизвестный формат строки.");
        int capacity = checked((int)CFStringGetMaximumSizeForEncoding(CFStringGetLength(value), Utf8) + 1);
        var buffer = new byte[capacity];
        if (!CFStringGetCString(value, buffer, buffer.Length, Utf8))
            throw new InvalidDataException("Не удалось прочитать значение сетевых настроек macOS.");
        return Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0));
    }

    private static CfObject EmptyDictionary()
    {
        nint library = NativeLibrary.Load(CoreFoundation);
        try
        {
            nint keys = NativeLibrary.GetExport(library, "kCFTypeDictionaryKeyCallBacks");
            nint values = NativeLibrary.GetExport(library, "kCFTypeDictionaryValueCallBacks");
            return Required(CFDictionaryCreateMutable(0, 0, keys, values), "Не удалось подготовить настройки прокси.");
        }
        finally { NativeLibrary.Free(library); }
    }

    private static CfObject Required(nint value, string message) => value != 0 ? new(value) : throw Failure(message);

    private static InvalidOperationException Failure(string message)
    {
        string? detail = Marshal.PtrToStringUTF8(SCErrorString(SCError()));
        return new InvalidOperationException(detail is null ? message : $"{message} {detail}");
    }

    private sealed class CfObject(nint pointer) : IDisposable
    {
        internal nint Pointer { get; private set; } = pointer;
        public void Dispose()
        {
            if (Pointer != 0) CFRelease(Pointer);
            Pointer = 0;
        }
    }

    [DllImport(SystemConfiguration)] private static extern nint SCPreferencesCreate(nint allocator, nint name, nint id);
    [DllImport(SystemConfiguration)] private static extern nint SCPreferencesCreateWithAuthorization(nint allocator, nint name, nint id, nint authorization);
    [DllImport(SystemConfiguration)] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SCPreferencesLock(nint preferences, [MarshalAs(UnmanagedType.U1)] bool wait);
    [DllImport(SystemConfiguration)] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SCPreferencesUnlock(nint preferences);
    [DllImport(SystemConfiguration)] private static extern void SCPreferencesSynchronize(nint preferences);
    [DllImport(SystemConfiguration)] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SCPreferencesCommitChanges(nint preferences);
    [DllImport(SystemConfiguration)] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SCPreferencesApplyChanges(nint preferences);
    [DllImport(SystemConfiguration)] private static extern nint SCNetworkSetCopyCurrent(nint preferences);
    [DllImport(SystemConfiguration)] private static extern nint SCNetworkSetCopyServices(nint set);
    [DllImport(SystemConfiguration)] private static extern nint SCNetworkServiceCopy(nint preferences, nint id);
    [DllImport(SystemConfiguration)] private static extern nint SCNetworkServiceGetServiceID(nint service);
    [DllImport(SystemConfiguration)] private static extern nint SCNetworkServiceGetName(nint service);
    [DllImport(SystemConfiguration)] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SCNetworkServiceGetEnabled(nint service);
    [DllImport(SystemConfiguration)] private static extern nint SCNetworkServiceCopyProtocol(nint service, nint type);
    [DllImport(SystemConfiguration)] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SCNetworkServiceAddProtocolType(nint service, nint type);
    [DllImport(SystemConfiguration)] private static extern nint SCNetworkProtocolGetConfiguration(nint protocol);
    [DllImport(SystemConfiguration)] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SCNetworkProtocolSetConfiguration(nint protocol, nint configuration);
    [DllImport(SystemConfiguration)] private static extern nint SCDynamicStoreCopyValue(nint store, nint key);
    [DllImport(SystemConfiguration)] private static extern int SCError();
    [DllImport(SystemConfiguration)] private static extern nint SCErrorString(int status);

    [DllImport(CoreFoundation)] private static extern nint CFStringCreateWithCString(nint allocator,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);
    [DllImport(CoreFoundation)] private static extern nint CFStringGetLength(nint value);
    [DllImport(CoreFoundation)] private static extern nint CFStringGetMaximumSizeForEncoding(nint length, uint encoding);
    [DllImport(CoreFoundation)] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool CFStringGetCString(nint value, [Out] byte[] buffer, nint capacity, uint encoding);
    [DllImport(CoreFoundation)] private static extern nint CFNumberCreate(nint allocator, nint type, ref int value);
    [DllImport(CoreFoundation)] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool CFNumberGetValue(nint value, nint type, out int result);
    [DllImport(CoreFoundation)] private static extern nuint CFGetTypeID(nint value);
    [DllImport(CoreFoundation)] private static extern nuint CFStringGetTypeID();
    [DllImport(CoreFoundation)] private static extern nuint CFNumberGetTypeID();
    [DllImport(CoreFoundation)] private static extern nint CFArrayGetCount(nint array);
    [DllImport(CoreFoundation)] private static extern nint CFArrayGetValueAtIndex(nint array, nint index);
    [DllImport(CoreFoundation)] private static extern nint CFDictionaryGetValue(nint dictionary, nint key);
    [DllImport(CoreFoundation)] private static extern nint CFDictionaryCreateMutableCopy(nint allocator, nint capacity, nint dictionary);
    [DllImport(CoreFoundation)] private static extern nint CFDictionaryCreateMutable(nint allocator, nint capacity, nint keyCallbacks, nint valueCallbacks);
    [DllImport(CoreFoundation)] private static extern void CFDictionarySetValue(nint dictionary, nint key, nint value);
    [DllImport(CoreFoundation)] private static extern void CFDictionaryRemoveValue(nint dictionary, nint key);
    [DllImport(CoreFoundation)] private static extern void CFRelease(nint value);

    [DllImport(Security)] private static extern int AuthorizationCreate(nint rights, nint environment, uint flags, out nint authorization);
    [DllImport(Security)] private static extern int AuthorizationFree(nint authorization, uint flags);
}
