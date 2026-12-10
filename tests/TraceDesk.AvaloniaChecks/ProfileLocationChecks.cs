using TraceDesk.Avalonia;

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
            Console.WriteLine("Default profile and legacy migration checks passed.");
        }
        finally { localData.Delete(recursive: true); }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
