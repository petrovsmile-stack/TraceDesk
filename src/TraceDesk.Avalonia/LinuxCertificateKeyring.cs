using System.Runtime.InteropServices;

namespace TraceDesk.Avalonia;

// libsecret talks to the desktop's Secret Service, including GNOME Keyring.
internal static class LinuxCertificateKeyring
{
    private const string Secret = "libsecret-1.so.0";
    private const string Glib = "libglib-2.0.so.0";
    private const string Gio = "libgio-2.0.so.0";
    private const string GObject = "libgobject-2.0.so.0";

    internal static string? Read(string id) => Access(id, null);
    internal static void Save(string id, string password) => Access(id, password);

    // Both synchronous operations run on a worker thread. A broken or locked service
    // must not prevent the user from switching back to manual entry.
    private static string? Access(string id, string? password)
    {
        if (password?.Contains('\0') == true)
            throw new IOException("Связка ключей не поддерживает нулевой символ в пароле.");
        nint glib = 0, attributes = 0, cancellable = 0, error = 0, value = 0;
        try
        {
            glib = NativeLibrary.Load(Glib);
            var free = NativeLibrary.GetExport(glib, "g_free");
            attributes = g_hash_table_new_full(NativeLibrary.GetExport(glib, "g_str_hash"),
                NativeLibrary.GetExport(glib, "g_str_equal"), free, free);
            g_hash_table_insert(attributes, g_strdup("application"), g_strdup("org.tracedesk.TraceDesk"));
            g_hash_table_insert(attributes, g_strdup("https-certificate"), g_strdup(id));

            cancellable = g_cancellable_new();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var registration = timeout.Token.Register(() => g_cancellable_cancel(cancellable));
            if (password == null)
            {
                value = secret_password_lookupv_sync(0, attributes, cancellable, ref error);
                if (error != 0) throw Unavailable();
                return value == 0 ? null : Marshal.PtrToStringUTF8(value);
            }

            nint utf8 = Marshal.StringToCoTaskMemUTF8(password);
            try
            {
                if (secret_password_storev_sync(0, attributes, 0, "TraceDesk HTTPS", utf8, cancellable, ref error) == 0 || error != 0)
                    throw Unavailable();
                return null;
            }
            finally { Marshal.ZeroFreeCoTaskMemUTF8(utf8); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new IOException("Для сохранения пароля нужна библиотека libsecret-1-0.", ex);
        }
        finally
        {
            if (value != 0) secret_password_free(value);
            if (error != 0) g_error_free(error);
            if (cancellable != 0) g_object_unref(cancellable);
            if (attributes != 0) g_hash_table_unref(attributes);
            if (glib != 0) NativeLibrary.Free(glib);
        }
    }

    private static IOException Unavailable() =>
        new("Не удалось получить доступ к связке ключей Linux. Проверьте, что она разблокирована.");

    [DllImport(Glib)] private static extern nint g_hash_table_new_full(nint hash, nint equal, nint freeKey, nint freeValue);
    [DllImport(Glib)] private static extern int g_hash_table_insert(nint table, nint key, nint value);
    [DllImport(Glib)] private static extern void g_hash_table_unref(nint table);
    [DllImport(Glib)] private static extern nint g_strdup([MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    [DllImport(Glib)] private static extern void g_error_free(nint error);
    [DllImport(Gio)] private static extern nint g_cancellable_new();
    [DllImport(Gio)] private static extern void g_cancellable_cancel(nint cancellable);
    [DllImport(GObject)] private static extern void g_object_unref(nint value);
    [DllImport(Secret)] private static extern nint secret_password_lookupv_sync(nint schema, nint attributes, nint cancellable, ref nint error);
    [DllImport(Secret)] private static extern int secret_password_storev_sync(nint schema, nint attributes, nint collection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string label, nint password, nint cancellable, ref nint error);
    [DllImport(Secret)] private static extern void secret_password_free(nint password);
}
