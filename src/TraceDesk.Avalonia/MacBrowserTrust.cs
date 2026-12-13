using System.Globalization;
using System.Security.Cryptography;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

internal enum MacTrustRule { Absent, CertificateOnly, ServerTls, OtherTrust, Conflict }

internal readonly record struct MacTrustEntry(MacTrustRule Rule, double Modified = 0);

internal interface IMacTrustStore
{
    MacTrustEntry Inspect(byte[] der);
    void AddCertificate(byte[] der);
    void SetServerTrust(byte[] der);
    void RemoveTrust(byte[] der);
    void DeleteCertificate(byte[] der);
}

internal sealed class MacBrowserTrust(string profile, IMacTrustStore keychain) : IBrowserTrust
{
    private readonly object gate = new();
    private readonly string receipt = Path.Combine(profile, "macos-https-trust.txt");

    public BrowserTrustStore Kind => BrowserTrustStore.MacKeychain;
    public string Location => "Связка ключей macOS по умолчанию";

    // A user edit or a different CA invalidates ownership, even if the display name is unchanged.
    private static string Stamp(byte[] der, MacTrustEntry entry) =>
        Convert.ToHexString(SHA256.HashData(der)) + " " + entry.Modified.ToString("R", CultureInfo.InvariantCulture);

    public BrowserTrustState Read(byte[] certificate)
    {
        lock (gate)
        {
            var entry = keychain.Inspect(certificate);
            return entry.Rule switch
            {
                MacTrustRule.Absent => BrowserTrustState.Missing,
                MacTrustRule.ServerTls when File.Exists(receipt) && File.ReadAllText(receipt) == Stamp(certificate, entry)
                    => BrowserTrustState.Installed,
                MacTrustRule.ServerTls or MacTrustRule.OtherTrust => BrowserTrustState.External,
                _ => BrowserTrustState.Conflict
            };
        }
    }

    public void Change(byte[] certificate, bool install)
    {
        lock (gate)
        {
            var state = Read(certificate);
            if (state is BrowserTrustState.External or BrowserTrustState.Conflict)
                throw new IOException("Сертификат или его настройки изменены вне TraceDesk. Проверьте их в «Связке ключей».");
            if (install == (state == BrowserTrustState.Installed)) return;

            if (install) Install(certificate);
            else
            {
                keychain.RemoveTrust(certificate);
                // Never delete a certificate if authorization was cancelled or another rule was added.
                if (keychain.Inspect(certificate).Rule == MacTrustRule.CertificateOnly)
                    keychain.DeleteCertificate(certificate);
                if (Read(certificate) != BrowserTrustState.Missing)
                    throw new IOException("Проверьте сертификат TraceDesk в «Связке ключей». Не удалось подтвердить удаление.");
                File.Delete(receipt);
            }
        }
    }

    private void Install(byte[] certificate)
    {
        string temporary = receipt + "." + Guid.NewGuid().ToString("N");
        try
        {
            // Reserve a writable receipt before asking macOS for authorization.
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                keychain.AddCertificate(certificate);
                try
                {
                    if (keychain.Inspect(certificate).Rule != MacTrustRule.CertificateOnly)
                        throw new IOException("Настройки сертификата изменились. Проверьте «Связку ключей».");
                    keychain.SetServerTrust(certificate);
                    var current = keychain.Inspect(certificate);
                    if (current.Rule != MacTrustRule.ServerTls)
                        throw new IOException("Не удалось подтвердить доверие для HTTPS. Проверьте «Связку ключей».");
                    using var writer = new StreamWriter(file);
                    writer.Write(Stamp(certificate, current));
                }
                catch
                {
                    if (keychain.Inspect(certificate).Rule == MacTrustRule.CertificateOnly)
                        keychain.DeleteCertificate(certificate);
                    throw;
                }
            }
            File.Move(temporary, receipt, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
