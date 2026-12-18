using TraceDesk.Core;

internal static class SystemProxyChecks
{
    private static readonly SystemProxyTarget Target = new("wifi", "Test Wi-Fi");

    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("tracedesk-system-proxy-");
        try
        {
            var platform = new Settings();
            var initial = platform.Read(Target.Id);
            using (var connection = new SystemProxyConnection(directory.FullName, platform))
            {
                connection.Enable(Target, 9090);
                Require(connection.ActiveTarget == Target && connection.HasRecovery, "save address and scope for recovery");
                Require(SystemProxyConnection.Equal(platform.Read(Target.Id), platform.ForListener(9090)), "apply HTTP/HTTPS proxy and mode");
                using var second = new SystemProxyConnection(directory.FullName, platform);
                Fails<IOException>(() => second.Restore(), "a second instance cannot restore an active connection");
                Require(connection.Restore() == ProxyRestoreResult.Restored && !connection.HasRecovery, "restore after disconnect");
                Require(SystemProxyConnection.Equal(platform.Read(Target.Id), initial), "restore unset as well as edited values");

                connection.Enable(Target, 9090);
                platform.Set("https", "changed-by-user:3128");
                var externallyChanged = platform.Read(Target.Id);
                Require(connection.Restore() == ProxyRestoreResult.ChangedExternally, "detect user edits");
                Require(SystemProxyConnection.Equal(platform.Read(Target.Id), externallyChanged), "retain user edits");
            }

            platform.Reset(initial);
            using (var first = new SystemProxyConnection(directory.FullName, platform))
                first.Enable(Target, 9090);
            using (var restarted = new SystemProxyConnection(directory.FullName, platform))
            {
                Require(restarted.HasRecovery && !restarted.OwnsRecovery, "recovery survives a restart");
                Require(restarted.Restore() == ProxyRestoreResult.Restored, "recover after restart");
                Require(SystemProxyConnection.Equal(platform.Read(Target.Id), initial), "restored original settings after restart");
            }

            using (var connection = new SystemProxyConnection(directory.FullName, platform))
            {
                platform.FailAfterChanges.Enqueue(1);
                Fails<InvalidOperationException>(() => connection.Enable(Target, 9090), "apply fails midway");
                Require(!connection.HasRecovery && !connection.OwnsRecovery, "successful rollback releases recovery");
                Require(SystemProxyConnection.Equal(platform.Read(Target.Id), initial), "partial apply is rolled back");

                platform.FailAfterChanges.Enqueue(1);
                platform.FailAfterChanges.Enqueue(0);
                Fails<InvalidOperationException>(() => connection.Enable(Target, 9090), "apply and rollback fail");
                Require(connection.HasRecovery && connection.OwnsRecovery, "failed rollback leaves a recovery record");
                Require(connection.Restore() == ProxyRestoreResult.Restored, "retry a failed rollback");

                connection.Enable(Target, 9090);
                platform.FailAfterChanges.Enqueue(1);
                Fails<InvalidOperationException>(() => connection.Restore(), "restore fails midway");
                Require(connection.HasRecovery && connection.OwnsRecovery, "preserve recovery on partial restore");
                Require(connection.Restore() == ProxyRestoreResult.Restored, "finish a partial restore");
                Require(SystemProxyConnection.Equal(platform.Read(Target.Id), initial), "finish with the original settings");
            }
            CheckWindows(directory.FullName);
            Console.WriteLine("PASS system proxy: apply, live localhost changes, disconnect, concurrent instance, crash recovery, external edits and partial writes.");
        }
        finally
        {
            foreach (var file in directory.EnumerateFiles()) file.Delete();
            directory.Delete();
        }
    }

    private static void CheckWindows(string directory)
    {
        var original = new ProxyProfile(5, "old.example.test:3128", "<local>");
        var settings = new WindowsSettings(original);
        var backend = new WindowsSystemProxy(settings);
        using var connection = new SystemProxyConnection(directory, backend);
        var target = connection.Targets().Single();
        Require(connection.SupportsLocalhostCapture, "Windows offers localhost capture");
        connection.Enable(target, 9090);
        Require(!connection.CapturesLocalhost && settings.Read() == new ProxyProfile(3, "127.0.0.1:9090", ""),
            "ordinary Windows capture applies the current-user listener with the standard bypass");
        connection.SetCaptureLocalhost(9090, true);
        connection.SetCaptureLocalhost(9090, true);
        Require(settings.Writes == 2 && connection.CapturesLocalhost && settings.Read().Bypass == "<-loopback>",
            "change the bypass in one write and ignore a repeat selection");
        connection.SetCaptureLocalhost(9090, false);
        Require(settings.Writes == 3 && !connection.CapturesLocalhost && settings.Read().Bypass == "" &&
            connection.ActiveTarget == target, "return to ordinary capture without disconnecting");
        settings.FailBeforeWrite = true;
        Fails<IOException>(() => connection.SetCaptureLocalhost(9090, true), "write failure reported");
        Require(!connection.CapturesLocalhost && settings.Read().Bypass == "" && connection.ActiveTarget == target,
            "failed switch retains the earlier mode");
        settings.FailAfterWrite = true;
        Fails<IOException>(() => connection.SetCaptureLocalhost(9090, true), "notification failure reported");
        Require(connection.CapturesLocalhost && settings.Read().Bypass == "<-loopback>" && connection.ActiveTarget == target,
            "report the actual mode after Windows applied the change");
        Require(connection.Restore() == ProxyRestoreResult.Restored && settings.Read() == original,
            "Windows adapter restores flags, server and bypass");
        connection.Enable(target, 9090, captureLocalhost: true);
        Require(connection.CapturesLocalhost && settings.Read() == new ProxyProfile(3, "127.0.0.1:9090", "<-loopback>"),
            "localhost capture applies the Windows loopback override");
        Require(connection.Restore() == ProxyRestoreResult.Restored && settings.Read() == original && !connection.CapturesLocalhost,
            "disconnect removes the loopback override and restores the original profile");
        foreach (bool applied in new[] { false, true })
        {
            using (var interrupted = new SystemProxyConnection(directory, backend))
            {
                interrupted.Enable(target, 9090);
                settings.FailBeforeWrite = !applied;
                settings.FailReadBack = true;
                Fails<IOException>(() => interrupted.SetCaptureLocalhost(9090, true), "read-back interrupted");
                Require(interrupted.HasRecovery && interrupted.ActiveTarget == null, "uncertain state requires recovery");
            }
            Require(connection.Restore() == ProxyRestoreResult.Restored && settings.Read() == original,
                "restart restores the original profile on either side of an interrupted switch");
        }
        connection.Enable(target, 9090, captureLocalhost: true);
        var edited = new ProxyProfile(3, "edited.example.test:8888", "");
        settings.Write(edited);
        Require(connection.Restore() == ProxyRestoreResult.ChangedExternally && settings.Read() == edited,
            "Windows adapter preserves a new proxy set outside TraceDesk");
        connection.Enable(target, 9090);
        settings.Write(original);
        Fails<InvalidOperationException>(() => connection.SetCaptureLocalhost(9090, true), "reject concurrent changes");
        Require(settings.Read() == original && !connection.HasRecovery && connection.ActiveTarget == null,
            "switching never overwrites an external profile");
    }

    private sealed class WindowsSettings(ProxyProfile initial) : IUserProxySettings
    {
        private ProxyProfile current = initial;
        internal int Writes { get; private set; }
        internal bool FailBeforeWrite, FailAfterWrite, FailReadBack;
        private bool failNextRead;
        public ProxyProfile Read()
        {
            if (!failNextRead) return current;
            failNextRead = false;
            throw new IOException("Simulated read failure");
        }

        public void Write(ProxyProfile state)
        {
            Writes++;
            failNextRead = FailReadBack;
            FailReadBack = false;
            bool fail = FailBeforeWrite || FailAfterWrite;
            if (!FailBeforeWrite) current = state;
            FailBeforeWrite = FailAfterWrite = false;
            if (fail) throw new IOException("Simulated write failure");
        }
    }

    private static void Fails<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException(message);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Settings : ISystemProxyPlatform
    {
        private Dictionary<string, string?> values = new() { ["http"] = null, ["https"] = "previous:80", ["mode"] = "auto" };
        internal Queue<int> FailAfterChanges { get; } = new();
        public string Name => "Test";
        public IReadOnlyList<SystemProxyTarget> Targets() => [Target];
        public Dictionary<string, string?> Read(string target)
        {
            Require(target == Target.Id, "restore only the selected network service");
            return new(values);
        }

        public Dictionary<string, string?> ForListener(int port) =>
            new() { ["http"] = $"127.0.0.1:{port}", ["https"] = $"127.0.0.1:{port}", ["mode"] = "manual" };

        public bool TryWrite(string target, Dictionary<string, string?> expected, Dictionary<string, string?> next)
        {
            if (!SystemProxyConnection.Equal(Read(target), expected)) return false;
            int failure = FailAfterChanges.TryDequeue(out int after) ? after : -1;
            foreach (var pair in next.Where(item => expected[item.Key] != item.Value))
            {
                if (failure-- == 0) throw new InvalidOperationException("Simulated platform write error");
                values[pair.Key] = pair.Value;
            }
            return true;
        }

        internal void Set(string key, string value) => values[key] = value;
        internal void Reset(Dictionary<string, string?> initial) => values = new(initial);
    }
}
