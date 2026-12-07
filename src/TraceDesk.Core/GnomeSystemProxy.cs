using System.Globalization;
using System.Runtime.InteropServices;

namespace TraceDesk.Core;

internal sealed class GnomeSystemProxy : ISystemProxyPlatform
{
    private const string Root = "org.gnome.system.proxy";
    private const string Http = Root + ".http";
    private const string Https = Root + ".https";
    private const string Gio = "libgio-2.0.so.0";
    private const string Glib = "libglib-2.0.so.0";
    private const string GObject = "libgobject-2.0.so.0";
    private static readonly SystemProxyTarget Target = new("gnome", "GNOME");

    // Apply the protocol settings before enabling manual mode.
    private static readonly (string Schema, string Key)[] Keys =
    [
        (Http, "host"), (Http, "port"), (Http, "use-authentication"),
        (Https, "host"), (Https, "port"), (Root, "mode")
    ];

    internal static bool InSupportedDesktop() =>
        (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "")
            .Split(':').Any(value => value.Equals("GNOME", StringComparison.OrdinalIgnoreCase));

    public string Name => Target.Name;
    public IReadOnlyList<SystemProxyTarget> Targets()
    {
        using var settings = Open(Target.Id);
        return [Target];
    }

    public Dictionary<string, string?> Read(string target)
    {
        using var settings = Open(target);
        return settings.Read();
    }

    public Dictionary<string, string?> ForListener(int port) => new()
    {
        [Key(Http, "host")] = "'127.0.0.1'",
        [Key(Http, "port")] = port.ToString(CultureInfo.InvariantCulture),
        [Key(Http, "use-authentication")] = "false",
        [Key(Https, "host")] = "'127.0.0.1'",
        [Key(Https, "port")] = port.ToString(CultureInfo.InvariantCulture),
        [Key(Root, "mode")] = "'manual'"
    };

    public bool TryWrite(string target, Dictionary<string, string?> expected, Dictionary<string, string?> values)
    {
        using var settings = Open(target);
        if (!SystemProxyConnection.Equal(settings.Read(), expected)) return false;
        var changes = Keys.Where(item => expected[Key(item.Schema, item.Key)] != values[Key(item.Schema, item.Key)]).ToArray();
        foreach (var (schema, key) in changes)
            if (g_settings_is_writable(settings[schema], key) == 0)
                throw new InvalidOperationException("Политика GNOME запрещает изменение настроек прокси.");

        foreach (string schema in new[] { Http, Https, Root }) g_settings_delay(settings[schema]);
        foreach (var (schema, key) in changes) Write(settings[schema], key, values[Key(schema, key)]);
        foreach (string schema in new[] { Http, Https, Root }) g_settings_apply(settings[schema]);
        g_settings_sync();
        return true;
    }

    private static Settings Open(string target)
    {
        if (target != Target.Id) throw new InvalidOperationException("Сеанс системного прокси GNOME недоступен.");
        try { return new Settings(); }
        catch (DllNotFoundException ex) { throw new InvalidOperationException("Библиотеки GSettings не найдены.", ex); }
    }

    private static void Write(nint settings, string key, string? value)
    {
        if (value is null)
        {
            g_settings_reset(settings, key);
            return;
        }
        nint existing = g_settings_get_value(settings, key);
        try
        {
            nint variant = g_variant_parse(g_variant_get_type(existing), value, 0, 0, out nint error);
            if (error != 0) g_error_free(error);
            if (variant == 0) throw new InvalidDataException("Сохранённое значение прокси GNOME имеет неверный формат.");
            g_variant_ref_sink(variant);
            try
            {
                if (g_settings_set_value(settings, key, variant) == 0)
                    throw new InvalidOperationException("Не удалось изменить настройки прокси GNOME.");
            }
            finally { g_variant_unref(variant); }
        }
        finally { g_variant_unref(existing); }
    }

    private static string Key(string schema, string key) => schema + ":" + key;

    private sealed class Settings : IDisposable
    {
        private readonly Dictionary<string, nint> handles = [];
        internal nint this[string schema] => handles[schema];

        internal Settings()
        {
            nint source = g_settings_schema_source_get_default();
            if (source == 0) throw new InvalidOperationException("Схемы настроек GNOME не установлены.");
            try
            {
                foreach (string id in new[] { Root, Http, Https })
                {
                    nint schema = g_settings_schema_source_lookup(source, id, 1);
                    if (schema == 0) throw new InvalidOperationException("Схемы proxy в GNOME не установлены.");
                    try
                    {
                        foreach (var item in Keys.Where(item => item.Schema == id))
                            if (g_settings_schema_has_key(schema, item.Key) == 0)
                                throw new InvalidOperationException("Версия схемы прокси GNOME не поддерживается.");
                        nint handle = g_settings_new_full(schema, 0, 0);
                        if (handle == 0) throw new InvalidOperationException("Не удалось открыть настройки прокси GNOME.");
                        handles.Add(id, handle);
                    }
                    finally { g_settings_schema_unref(schema); }
                }
            }
            catch { Dispose(); throw; }
        }

        internal Dictionary<string, string?> Read()
        {
            var profile = new Dictionary<string, string?>();
            foreach (var (schema, key) in Keys)
            {
                nint value = g_settings_get_user_value(this[schema], key);
                if (value == 0)
                {
                    profile.Add(Key(schema, key), null);
                    continue;
                }
                nint printed = 0;
                try
                {
                    printed = g_variant_print(value, 0);
                    profile.Add(Key(schema, key), Marshal.PtrToStringUTF8(printed));
                }
                finally
                {
                    g_free(printed);
                    g_variant_unref(value);
                }
            }
            return profile;
        }

        public void Dispose()
        {
            foreach (nint handle in handles.Values) g_object_unref(handle);
            handles.Clear();
        }
    }

    [DllImport(Gio)] private static extern nint g_settings_schema_source_get_default();
    [DllImport(Gio)] private static extern nint g_settings_schema_source_lookup(nint source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string id, int recursive);
    [DllImport(Gio)] private static extern int g_settings_schema_has_key(nint schema, [MarshalAs(UnmanagedType.LPUTF8Str)] string key);
    [DllImport(Gio)] private static extern void g_settings_schema_unref(nint schema);
    [DllImport(Gio)] private static extern nint g_settings_new_full(nint schema, nint backend, nint path);
    [DllImport(Gio)] private static extern nint g_settings_get_user_value(nint settings, [MarshalAs(UnmanagedType.LPUTF8Str)] string key);
    [DllImport(Gio)] private static extern nint g_settings_get_value(nint settings, [MarshalAs(UnmanagedType.LPUTF8Str)] string key);
    [DllImport(Gio)] private static extern int g_settings_is_writable(nint settings, [MarshalAs(UnmanagedType.LPUTF8Str)] string key);
    [DllImport(Gio)] private static extern int g_settings_set_value(nint settings, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, nint value);
    [DllImport(Gio)] private static extern void g_settings_reset(nint settings, [MarshalAs(UnmanagedType.LPUTF8Str)] string key);
    [DllImport(Gio)] private static extern void g_settings_delay(nint settings);
    [DllImport(Gio)] private static extern void g_settings_apply(nint settings);
    [DllImport(Gio)] private static extern void g_settings_sync();

    [DllImport(Glib)] private static extern nint g_variant_get_type(nint value);
    [DllImport(Glib)] private static extern nint g_variant_parse(nint type, [MarshalAs(UnmanagedType.LPUTF8Str)] string text,
        nint limit, nint end, out nint error);
    [DllImport(Glib)] private static extern nint g_variant_ref_sink(nint value);
    [DllImport(Glib)] private static extern nint g_variant_print(nint value, int annotateTypes);
    [DllImport(Glib)] private static extern void g_variant_unref(nint value);
    [DllImport(Glib)] private static extern void g_error_free(nint error);
    [DllImport(Glib)] private static extern void g_free(nint pointer);
    [DllImport(GObject)] private static extern void g_object_unref(nint value);
}
