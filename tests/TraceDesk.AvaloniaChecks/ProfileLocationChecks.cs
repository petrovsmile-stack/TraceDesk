using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class ProfileLocationChecks
{
    internal static void Run()
    {
        var localData = Directory.CreateTempSubdirectory("tracedesk-profile-");
        try
        {
            string root = localData.FullName;
            string current = Path.Combine(root, "TraceDesk");
            string legacy = Path.Combine(root, "TraceDesk.Avalonia");
            string Resolve(bool migrate, string? requested = null) =>
                ProfileLocation.Resolve(root, requested, migrate, out _);

            Check(Resolve(true) == current, "a fresh profile uses TraceDesk");
            Directory.CreateDirectory(legacy);
            string oldJournal = Path.Combine(legacy, "journal.sqlite");
            File.WriteAllText(oldJournal, "journal");
            File.WriteAllText(oldJournal + "-wal", "pending journal rows");
            File.WriteAllText(oldJournal + "-shm", "shared memory index");
            File.WriteAllText(Path.Combine(legacy, "resource-location.json"),
                System.Text.Json.JsonSerializer.Serialize(new { Active = legacy, Pending = (string?)null }));
            Directory.CreateDirectory(Path.Combine(legacy, "responses"));
            File.WriteAllText(Path.Combine(legacy, "responses", "fixture.body"), "response");
            Check(Resolve(false) == legacy && !Directory.Exists(current),
                "read-only startup can find the legacy profile before migration");
            using (File.Open(oldJournal + ".writer.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                Check(Resolve(true) == legacy && !Directory.Exists(current),
                    "the active legacy journal prevents a partial copy");
            Check(Resolve(true, legacy) == current && File.Exists(oldJournal),
                "desktop startup copies the legacy profile and preserves the original");
            Check(File.ReadAllText(Path.Combine(current, "journal.sqlite")) == "journal" &&
                File.ReadAllText(Path.Combine(current, "journal.sqlite-wal")) == "pending journal rows" &&
                File.ReadAllText(Path.Combine(current, "responses", "fixture.body")) == "response" &&
                !File.Exists(Path.Combine(current, "journal.sqlite-shm")) &&
                !File.Exists(Path.Combine(current, "journal.sqlite.writer.lock")),
                "migration copies journal data and resource bodies without copying the writer lease");
            Check(AvaloniaResourceLocation.Resolve(current, apply: false, out _) == current,
                "the copied resource pointer follows the renamed profile");
            File.WriteAllText(Path.Combine(current, "journal.sqlite"), "new rows");
            Check(Resolve(true) == current && File.ReadAllText(Path.Combine(current, "journal.sqlite")) == "new rows",
                "an existing destination is never overwritten");
            string separate = Path.Combine(root, "custom");
            Check(Resolve(true, separate) == separate, "an explicitly selected profile is preserved");
            string external = Path.Combine(root, "external");
            Directory.CreateDirectory(external);
            string authority = OperatingSystem.IsWindows() ? "authority.dpapi" : "authority-encrypted.json";
            File.WriteAllText(Path.Combine(external, authority), "active certificate");
            using (var db = new DiskJournal(external)) { }
            using (var db = new JournalDatabase(Path.Combine(external, "journal.sqlite")))
                db.Execute("UPDATE settings SET last_id=7 WHERE key=1");
            File.WriteAllText(Path.Combine(current, "resource-location.json"),
                System.Text.Json.JsonSerializer.Serialize(new { Active = external, Pending = current }));
            var imported = ProfileStorage.Resolve(current);
            using var copiedDb = new JournalDatabase(Path.Combine(imported.DirectoryPath, "journal.sqlite"), readOnly: true);
            using var sourceDb = new JournalDatabase(Path.Combine(external, "journal.sqlite"), readOnly: true);
            Check(copiedDb.Number("SELECT last_id FROM settings") == 7 && sourceDb.Number("SELECT last_id FROM settings") == 7 &&
                File.ReadAllText(Path.Combine(imported.DirectoryPath, authority)) == "active certificate" &&
                File.ReadAllText(Path.Combine(current, "journal.sqlite")) == "new rows",
                "separate history preserves both original generations and the active certificate");
            _ = AvaloniaResourceLocation.Resolve(current, apply: true, out _);
            Check(ProfileStorage.Resolve(current).DirectoryPath == imported.DirectoryPath,
                "resource relocation never switches journal generations after upgrade");
            var fresh = ProfileStorage.Resolve(separate);
            File.WriteAllText(Path.Combine(separate, "resource-location.json"),
                System.Text.Json.JsonSerializer.Serialize(new { Active = external, Pending = (string?)null }));
            Check(fresh.DirectoryPath == separate && ProfileStorage.Resolve(separate).DirectoryPath == separate,
                "new profiles keep their journal and CA when adopting existing resources");
            string original = Path.Combine(root, "profile-before-switch");
            string empty = Path.Combine(root, "empty-external");
            Directory.CreateDirectory(original);
            Directory.CreateDirectory(empty);
            using (var db = new DiskJournal(original)) { }
            using (var db = new DiskJournal(empty)) { }
            using (var db = new JournalDatabase(Path.Combine(original, "journal.sqlite")))
                db.Execute("UPDATE settings SET last_id=11");
            File.WriteAllText(Path.Combine(original, "resource-location.json"),
                System.Text.Json.JsonSerializer.Serialize(new { Active = empty, Pending = (string?)null }));
            var restored = ProfileStorage.Resolve(original);
            using var originalHistory = new JournalDatabase(Path.Combine(restored.DirectoryPath, "journal.sqlite"), readOnly: true);
            Check(originalHistory.Number("SELECT last_id FROM settings") == 11,
                "an unused external journal cannot hide the previous history");
            string offline = Path.Combine(root, "unplugged-profile");
            string offlineResources = Path.Combine(root, "unplugged-resources");
            Directory.CreateDirectory(offline);
            File.WriteAllText(Path.Combine(offline, "resource-location.json"),
                System.Text.Json.JsonSerializer.Serialize(new { Active = offlineResources, Pending = current }));
            try { ProfileStorage.Resolve(offline); throw new Exception("Unavailable resources permanently switched the journal"); }
            catch (IOException) { }
            Directory.CreateDirectory(offlineResources);
            File.WriteAllText(Path.Combine(offlineResources, authority), "restored certificate");
            Check(ProfileStorage.Resolve(offline).CertificateAccount == offlineResources,
                "reconnecting a missing resource directory retries the one-time decision");
            string oldRoot = Path.Combine(root, "legacy-test");
            string oldProfile = Path.Combine(oldRoot, "TraceDesk.Avalonia");
            string oldStorage = Path.Combine(oldProfile, "profile-storage-v1");
            Directory.CreateDirectory(oldStorage);
            File.WriteAllText(Path.Combine(oldStorage, "source.txt"), external);
            using (ProfileStorage.OpenLease(oldStorage))
                Check(ProfileLocation.Resolve(oldRoot, null, true, out _) == oldProfile &&
                    !Directory.Exists(Path.Combine(oldRoot, "TraceDesk")), "migration waits for the actual journal writer");
            Console.WriteLine("Default profile and legacy migration checks passed.");
        }
        finally { localData.Delete(recursive: true); }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
