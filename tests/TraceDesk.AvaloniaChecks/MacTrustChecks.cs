using System.Security.Cryptography;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class MacTrustChecks
{
    private sealed class Keychain : IMacTrustStore
    {
        internal MacTrustEntry Entry;
        internal bool Cancel;
        internal int Writes;

        public MacTrustEntry Inspect(byte[] der) => Entry;
        public void AddCertificate(byte[] der) => Set(MacTrustRule.Absent, MacTrustRule.CertificateOnly);
        public void SetServerTrust(byte[] der) => Set(MacTrustRule.CertificateOnly, MacTrustRule.ServerTls, true);
        public void RemoveTrust(byte[] der) => Set(MacTrustRule.ServerTls, MacTrustRule.CertificateOnly, true);
        public void DeleteCertificate(byte[] der) => Set(MacTrustRule.CertificateOnly, MacTrustRule.Absent);

        private void Set(MacTrustRule from, MacTrustRule to, bool authorize = false)
        {
            if (Entry.Rule != from) throw new InvalidOperationException($"Unexpected transition {Entry.Rule} to {to}");
            if (authorize && Cancel) throw new IOException("Cancelled");
            Entry = new(to, ++Writes + 0.125);
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action)
    {
        try { action(); throw new InvalidOperationException("Unexpected change to keychain"); }
        catch (IOException) { }
    }

    internal static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("tracedesk-mac-trust-");
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var root = Certificates.CreateRoot(key);
            using var other = Certificates.CreateRoot(key);
            var der = root.RawData;
            var keychain = new Keychain();
            var store = new MacBrowserTrust(temp.FullName, keychain);
            Check(store.Read(der) == BrowserTrustState.Missing && keychain.Writes == 0, "Opening is read-only");
            keychain.Cancel = true;
            Reject(() => store.Change(der, true));
            Check(store.Read(der) == BrowserTrustState.Missing && !temp.EnumerateFiles().Any(), "Cancelled setup cleaned up");
            keychain.Cancel = false;
            store.Change(der, true);
            store = new MacBrowserTrust(temp.FullName, keychain);
            Check(store.Read(der) == BrowserTrustState.Installed, "Own rule recognized after restart");
            Check(store.Read(other.RawData) == BrowserTrustState.External, "Receipt is bound to the exact public CA");
            int writes = keychain.Writes;
            store.Change(der, true);
            keychain.Cancel = true;
            Reject(() => store.Change(der, false));
            Check(keychain.Writes == writes && store.Read(der) == BrowserTrustState.Installed, "Cancelled removal preserved trust");
            keychain.Cancel = false;
            var installed = keychain.Entry;
            keychain.Entry = installed with { Modified = installed.Modified + 1 };
            Check(store.Read(der) == BrowserTrustState.External, "User edit invalidates ownership");
            Reject(() => store.Change(der, false));
            keychain.Entry = installed;
            store.Change(der, false);
            Check(store.Read(der) == BrowserTrustState.Missing && !temp.EnumerateFiles().Any(), "Removal cleared certificate and receipt");
            writes = keychain.Writes;
            foreach (var rule in new[] { MacTrustRule.ServerTls, MacTrustRule.OtherTrust, MacTrustRule.CertificateOnly, MacTrustRule.Conflict })
            {
                keychain.Entry = new(rule);
                Reject(() => store.Change(der, true));
                Reject(() => store.Change(der, false));
            }
            Check(keychain.Writes == writes, "Manual imports and existing trust rules unchanged");
            Console.WriteLine("PASS  macOS user trust with simulated keychain: cancellation, rollback, persistence, ownership, removal");
        }
        finally { temp.Delete(true); }
    }
}
