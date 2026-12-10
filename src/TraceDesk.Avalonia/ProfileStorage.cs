using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal sealed record ProfileStorage(string DirectoryPath, string CertificateAccount, string? Message)
{
    // Publishing the directory commits both the copied SQLite files and the one-time decision.
    // A marker without source.txt keeps new profiles at their existing root.
    internal static ProfileStorage Resolve(string profile)
    {
        Directory.CreateDirectory(profile);
        string destination = Path.Combine(profile, "profile-storage-v1");
        bool migrated = false;
        if (!Directory.Exists(destination))
        {
            string active = AvaloniaResourceLocation.Resolve(profile, apply: false, out var warning);
            if (warning != null)
                throw new IOException("Не удалось определить прежний журнал. Подключите папку ресурсов и откройте профиль повторно. " + warning);
            string stage = Path.Combine(profile, ".profile-storage-" + Guid.NewGuid().ToString("N"));
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stage);
            else Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            try
            {
                if (!ProfileLocation.SamePath(active, profile) &&
                    (File.Exists(Path.Combine(active, "journal.sqlite")) || File.Exists(Path.Combine(active, AuthorityFile))))
                {
                    // The preceding desktop version wrote directly into its active resource folder.
                    // Hold its writer lease while copying the WAL and database as one generation.
                    using var lease = OpenLease(active);
                    using var originalLease = OpenLease(profile);
                    string journal = HasHistory(active) || !File.Exists(Path.Combine(profile, "journal.sqlite")) ? active : profile;
                    foreach (string name in new[] { "journal.sqlite", "journal.sqlite-wal" })
                    {
                        string source = Path.Combine(journal, name);
                        if (File.Exists(source)) File.Copy(source, Path.Combine(stage, name));
                    }
                    string account = File.Exists(Path.Combine(active, AuthorityFile)) ? active : profile;
                    if (File.Exists(Path.Combine(account, AuthorityFile)))
                        File.Copy(Path.Combine(account, AuthorityFile), Path.Combine(stage, AuthorityFile));
                    File.WriteAllText(Path.Combine(stage, "certificate-account.txt"), account);
                    File.WriteAllText(Path.Combine(stage, "source.txt"), journal);
                    Publish();
                    migrated = true;
                }
                else Publish();
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }

            void Publish()
            {
                try { Directory.Move(stage, destination); }
                catch (IOException) when (Directory.Exists(destination)) { }
            }
        }
        string sourcePath = Path.Combine(destination, "source.txt");
        if (!File.Exists(sourcePath)) return new(profile, profile, null);
        string previous = File.ReadAllText(sourcePath);
        return new(destination, File.ReadAllText(Path.Combine(destination, "certificate-account.txt")),
            migrated ? $"Используется история из {previous}. Исходные журналы сохранены отдельно. Текущий журнал: {destination}." : null);
    }

    private static string AuthorityFile => OperatingSystem.IsWindows() ? "authority.dpapi" : "authority-encrypted.json";

    private static bool HasHistory(string directory)
    {
        string path = Path.Combine(directory, "journal.sqlite");
        if (!File.Exists(path) || new FileInfo(path).Length == 0) return false;
        using var db = new JournalDatabase(path, readOnly: true);
        return db.Number("SELECT last_id FROM settings WHERE key=1") > 0 ||
            db.Number("SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='reproduction_steps')") != 0 &&
            db.Number("SELECT EXISTS(SELECT 1 FROM reproduction_steps)") != 0;
    }

    internal static string ExistingDirectory(string profile)
    {
        string marker = Path.Combine(profile, "profile-storage-v1");
        if (Directory.Exists(marker))
            return File.Exists(Path.Combine(marker, "source.txt")) ? marker : profile;
        return AvaloniaResourceLocation.Resolve(profile, apply: false, out _);
    }

    internal static FileStream OpenLease(string directory)
    {
        try { return File.Open(Path.Combine(directory, "journal.sqlite.writer.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 11 or 32 or 33 or 35)
        { throw new TraceDesk.Core.JournalInUseException(directory, ex); }
    }
}
