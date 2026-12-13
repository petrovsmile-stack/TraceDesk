using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace TraceDesk.Avalonia;

internal static partial class MacCertificateKeychain
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int ItemNotFound = -25300;
    private static readonly nint securityLibrary = NativeLibrary.Load(Security);
    private static readonly nint foundationLibrary = NativeLibrary.Load(Foundation);

    private static nint Constant(nint library, string symbol) =>
        Marshal.ReadIntPtr(NativeLibrary.GetExport(library, symbol));

    private static nint Dictionary() => CFDictionaryCreateMutable(0, 0,
        NativeLibrary.GetExport(foundationLibrary, "kCFTypeDictionaryKeyCallBacks"),
        NativeLibrary.GetExport(foundationLibrary, "kCFTypeDictionaryValueCallBacks"));

    private static void Set(nint dictionary, string key, nint value) =>
        CFDictionarySetValue(dictionary, Constant(securityLibrary, key), value);

    private static void WithItem(string directory, Action<nint> action)
    {
        var service = CFStringCreateWithCString(0, "TraceDesk HTTPS", 0x08000100);
        var account = CFStringCreateWithCString(0, Path.GetFullPath(directory), 0x08000100);
        var query = Dictionary();
        try
        {
            Set(query, "kSecClass", Constant(securityLibrary, "kSecClassGenericPassword"));
            Set(query, "kSecAttrService", service);
            Set(query, "kSecAttrAccount", account);
            action(query);
        }
        finally { CFRelease(query); CFRelease(account); CFRelease(service); }
    }

    internal static string? Read(string directory)
    {
        string? password = null;
        WithItem(directory, query =>
        {
            Set(query, "kSecReturnData", Constant(foundationLibrary, "kCFBooleanTrue"));
            int status = SecItemCopyMatching(query, out var data);
            if (status == ItemNotFound) return;
            Check(status);
            try { password = Marshal.PtrToStringUTF8(CFDataGetBytePtr(data), checked((int)CFDataGetLength(data))); }
            finally { CFRelease(data); }
        });
        return password;
    }

    internal static void Save(string directory, string password)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(password);
        try
        {
            WithItem(directory, query =>
            {
                var data = CFDataCreate(0, bytes, bytes.Length);
                var changes = Dictionary();
                try
                {
                    Set(changes, "kSecValueData", data);
                    int status = SecItemUpdate(query, changes);
                    if (status == ItemNotFound)
                    {
                        Set(query, "kSecValueData", data);
                        status = SecItemAdd(query, 0);
                    }
                    Check(status);
                }
                finally { CFRelease(changes); CFRelease(data); }
            });
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static void Check(int status)
    {
        if (status != 0) throw new IOException($"Связка ключей macOS вернула ошибку {status}.");
    }

    [DllImport(Security)] private static extern int SecItemCopyMatching(nint query, out nint result);
    [DllImport(Security)] private static extern int SecItemUpdate(nint query, nint changes);
    [DllImport(Security)] private static extern int SecItemAdd(nint attributes, nint result);
    [DllImport(Foundation)] private static extern nint CFStringCreateWithCString(nint allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);
    [DllImport(Foundation)] private static extern nint CFDictionaryCreateMutable(nint allocator, nint capacity, nint keys, nint values);
    [DllImport(Foundation)] private static extern void CFDictionarySetValue(nint dictionary, nint key, nint value);
    [DllImport(Foundation)] private static extern nint CFDataCreate(nint allocator, byte[] bytes, nint length);
    [DllImport(Foundation)] private static extern nint CFDataGetLength(nint data);
    [DllImport(Foundation)] private static extern nint CFDataGetBytePtr(nint data);
    [DllImport(Foundation)] private static extern void CFRelease(nint value);
}
