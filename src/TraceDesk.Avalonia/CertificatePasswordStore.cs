namespace TraceDesk.Avalonia;

internal sealed record CertificatePasswordStore(string RememberLabel, Func<string?> Read, Action<string> Save)
{
    internal static CertificatePasswordStore? Create(string directory, string account)
    {
        if (OperatingSystem.IsMacOS())
            return new("Запомнить в Связке ключей macOS", () => MacCertificateKeychain.Read(account),
                password => MacCertificateKeychain.Save(account, password));
        if (OperatingSystem.IsLinux())
            return Linux(directory, LinuxCertificateKeyring.Read, LinuxCertificateKeyring.Save);
        return null;
    }

    internal static CertificatePasswordStore Linux(string directory, Func<string, string?> read, Action<string, string> save)
    {
        // Only a random lookup ID is stored in the profile. Never open the keyring before opt-in.
        string path = Path.Combine(directory, "https-keyring-id.txt");
        string? Id() => File.Exists(path) && Guid.TryParseExact(File.ReadAllText(path), "N", out var id)
            ? id.ToString("N") : null;

        void SavePassword(string password)
        {
            if (Id() is { } existing)
            {
                save(existing, password);
                return;
            }
            string id = Guid.NewGuid().ToString("N");
            File.WriteAllText(path, id);
            try { save(id, password); }
            catch
            {
                File.Delete(path);
                throw;
            }
        }

        return new("Запомнить пароль в связке ключей", () => Id() is { } id ? read(id) : null, SavePassword);
    }
}
