using System.Text.Json;

namespace TraceDesk.Core;

public sealed record SystemProxyTarget(string Id, string Name)
{
    public override string ToString() => Name;
}

public enum ProxyRestoreResult { None, Restored, ChangedExternally }

internal interface ISystemProxyPlatform
{
    string Name { get; }
    bool SupportsLocalhostCapture => false;
    IReadOnlyList<SystemProxyTarget> Targets();
    Dictionary<string, string?> Read(string target);
    Dictionary<string, string?> ForListener(int port);
    Dictionary<string, string?> ForLocalhostListener(int port) =>
        throw new NotSupportedException("Захват localhost через системный прокси доступен в Windows.");
    bool TryWrite(string target, Dictionary<string, string?> expected, Dictionary<string, string?> values);
}

public sealed class SystemProxyConnection : IDisposable
{
    private sealed record Recovery(string Platform, SystemProxyTarget Target, Dictionary<string, string?> Original,
        Dictionary<string, string?> Applied, bool Complete, Dictionary<string, string?>? Pending = null);

    private readonly string journal;
    private readonly ISystemProxyPlatform platform;
    private readonly object gate = new();
    private FileStream? lease;

    internal SystemProxyConnection(string directory, ISystemProxyPlatform platform)
    {
        this.platform = platform;
        journal = Path.Combine(directory, "system-proxy-recovery.json");
    }

    public static SystemProxyConnection? Create(string directory)
    {
        if (OperatingSystem.IsWindows()) return new(directory, new WindowsSystemProxy(new WindowsProxy.WinInetSettings()));
        if (OperatingSystem.IsMacOS()) return new(directory, new MacSystemProxy());
        if (OperatingSystem.IsLinux() && GnomeSystemProxy.InSupportedDesktop())
            return new(directory, new GnomeSystemProxy());
        return null;
    }

    public string PlatformName => platform.Name;
    public bool SupportsLocalhostCapture => platform.SupportsLocalhostCapture;
    public bool HasRecovery => File.Exists(journal);
    public bool OwnsRecovery => lease != null;
    public SystemProxyTarget? ActiveTarget { get; private set; }
    public bool CapturesLocalhost { get; private set; }
    public IReadOnlyList<SystemProxyTarget> Targets() => platform.Targets();

    public void Enable(SystemProxyTarget target, int port, bool captureLocalhost = false)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        lock (gate)
        {
            if (lease != null) throw new InvalidOperationException("Сначала отключите системный прокси TraceDesk.");
            Acquire();
            bool created = false;
            try
            {
                if (HasRecovery) throw new InvalidOperationException("Сначала восстановите прежние настройки прокси.");
                var original = platform.Read(target.Id);
                var applied = captureLocalhost ? platform.ForLocalhostListener(port) : platform.ForListener(port);
                Save(new Recovery(platform.Name, target, original, applied, Complete: false));
                created = true;
                if (!platform.TryWrite(target.Id, original, applied))
                    throw new InvalidOperationException("Настройки изменились во время подключения.");
                if (!Equal(platform.Read(target.Id), applied))
                    throw new InvalidOperationException("Система не применила настройки прокси TraceDesk.");
                Save(new Recovery(platform.Name, target, original, applied, Complete: true));
                ActiveTarget = target;
                CapturesLocalhost = captureLocalhost;
            }
            catch (Exception error)
            {
                if (created)
                {
                    try { RestoreCore(); }
                    catch (Exception restore)
                    {
                        throw new InvalidOperationException(
                            $"{error.Message} Восстановление настроек ожидает повтора. {restore.Message}", restore);
                    }
                }
                else Release();
                throw;
            }
        }
    }

    public void SetCaptureLocalhost(int port, bool captureLocalhost)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        lock (gate)
        {
            if (!SupportsLocalhostCapture) throw new NotSupportedException("Захват localhost доступен в Windows.");
            if (lease == null || ActiveTarget is not { } target)
                throw new InvalidOperationException("Системный прокси не подключён.");
            if (CapturesLocalhost == captureLocalhost) return;

            var recovery = ReadRecovery();
            var expected = CapturesLocalhost ? platform.ForLocalhostListener(port) : platform.ForListener(port);
            if (!recovery.Complete || recovery.Target != target || !Equal(recovery.Applied, expected))
                throw new InvalidOperationException("Сначала восстановите прежние настройки прокси.");

            // Either profile may be live if the process exits during the Windows write.
            var next = captureLocalhost ? platform.ForLocalhostListener(port) : platform.ForListener(port);
            Save(recovery with { Pending = next });
            bool conflict = false;
            try
            {
                conflict = !platform.TryWrite(target.Id, expected, next);
            }
            finally
            {
                // A failed notification can follow a successful settings write.
                ConfirmCaptureMode(recovery, next, captureLocalhost, conflict);
            }
            if (CapturesLocalhost != captureLocalhost)
                throw new InvalidOperationException("Система не применила настройки прокси TraceDesk.");
        }
    }

    private void ConfirmCaptureMode(Recovery recovery, Dictionary<string, string?> next, bool captureLocalhost, bool conflict)
    {
        try
        {
            var current = conflict ? null : platform.Read(recovery.Target.Id);
            if (current == null || (!Equal(current, next) && !Equal(current, recovery.Applied)))
            {
                File.Delete(journal);
                Release();
                throw new InvalidOperationException("Настройки прокси изменены вне TraceDesk.");
            }
            Save(recovery with { Applied = current });
            if (Equal(current, next)) CapturesLocalhost = captureLocalhost;
        }
        catch
        {
            // Until the profile is confirmed, offer recovery instead of another switch.
            ActiveTarget = null;
            CapturesLocalhost = false;
            throw;
        }
    }

    public ProxyRestoreResult Restore()
    {
        lock (gate)
        {
            if (!HasRecovery)
            {
                Release();
                return ProxyRestoreResult.None;
            }
            bool owned = lease != null;
            if (!owned) Acquire();
            try { return RestoreCore(); }
            catch
            {
                if (!owned) Release();
                throw;
            }
        }
    }

    private Recovery ReadRecovery()
    {
        var recovery = JsonSerializer.Deserialize<Recovery>(File.ReadAllText(journal))
            ?? throw new InvalidDataException("Повреждён файл восстановления прокси.");
        if (recovery.Platform != platform.Name)
            throw new InvalidDataException("Файл восстановления относится к другой платформе.");
        return recovery;
    }

    private ProxyRestoreResult RestoreCore()
    {
        var recovery = ReadRecovery();
        string target = recovery.Target.Id;
        var current = platform.Read(target);
        if (recovery.Pending is { } pending && Equal(current, pending))
            recovery = recovery with { Applied = pending, Pending = null };
        if (!SameKeys(current, recovery.Original) || !SameKeys(current, recovery.Applied))
            throw new InvalidDataException("В файле восстановления отсутствуют настройки прокси.");

        bool original = Equal(current, recovery.Original);
        bool owned = Equal(current, recovery.Applied) || (!recovery.Complete && current.All(value =>
            value.Value == recovery.Original[value.Key] || value.Value == recovery.Applied[value.Key]));
        var result = original ? ProxyRestoreResult.None : ProxyRestoreResult.ChangedExternally;
        if (!original && owned)
        {
            // A second attempt can finish a partial restore of a multi-key backend.
            if (recovery.Complete) Save(recovery with { Complete = false });
            if (!platform.TryWrite(target, current, recovery.Original))
            {
                if (recovery.Complete) Save(recovery);
                throw new InvalidOperationException("Настройки изменились во время восстановления прокси.");
            }
            if (!Equal(platform.Read(target), recovery.Original))
                throw new InvalidOperationException("Не удалось восстановить прежние настройки прокси.");
            result = ProxyRestoreResult.Restored;
        }
        File.Delete(journal);
        Release();
        return result;
    }

    private void Acquire()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        try { lease = new FileStream(journal + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) { throw new IOException("Системный прокси уже управляется другим окном TraceDesk.", ex); }
    }

    private void Save(Recovery recovery)
    {
        string temp = journal + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temp, options))
            {
                JsonSerializer.Serialize(stream, recovery);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, journal, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    internal static bool Equal(Dictionary<string, string?> left, Dictionary<string, string?> right) =>
        left.Count == right.Count && left.All(item => right.TryGetValue(item.Key, out string? value) && item.Value == value);

    private static bool SameKeys(Dictionary<string, string?> left, Dictionary<string, string?> right) =>
        left.Count == right.Count && left.Keys.All(right.ContainsKey);

    private void Release()
    {
        ActiveTarget = null;
        CapturesLocalhost = false;
        lease?.Dispose();
        lease = null;
    }

    public void Dispose() { lock (gate) Release(); }
}
