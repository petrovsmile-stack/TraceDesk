using System.Runtime.InteropServices;
using System.Security.Cryptography;
using TraceDesk.Core;

internal static class NssTrustChecks
{
    internal static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("tracedesk-nss-");
        try { Verify(temp.FullName); }
        finally { temp.Delete(true); }
    }

    private static void Verify(string home)
    {
        static void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
        }

        string data = Path.Combine(home, "data");
        Check(LinuxBrowserTrust.ResolveDirectory(home, null) == Path.Combine(home, ".local", "share", "pki", "nssdb"), "Default data directory");
        Check(LinuxBrowserTrust.ResolveDirectory(home, data) == Path.Combine(data, "pki", "nssdb"), "Custom XDG data directory");
        string path = Directory.CreateDirectory(Path.Combine(home, ".pki", "nssdb")).FullName;
        Check(LinuxBrowserTrust.ResolveDirectory(home, data) == path, "Legacy database takes precedence");
        var store = new LinuxBrowserTrust(path);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var root = Certificates.CreateRoot(key);
        using var other = Certificates.CreateRoot(key);
        try { store.Read(root.RawData); throw new InvalidOperationException("Accepted missing database"); }
        catch (IOException) { }
        Check(!Directory.EnumerateFileSystemEntries(path).Any(), "Read must not create a database");

        // Initialize an empty, temporary SQL database exactly once. Never open a real browser profile.
        Check(NSS_InitReadWrite("sql:" + path) == 0, "Create test database");
        try
        {
            nint slot = PK11_GetInternalKeySlot();
            Check(slot != 0, "Test slot");
            try { Check(PK11_InitPin(slot, 0, "") == 0, "Initialize test slot"); }
            finally { PK11_FreeSlot(slot); }
            try { store.Read(root.RawData); throw new InvalidOperationException("Reused an existing NSS context"); }
            catch (IOException) { }
        }
        finally { Check(NSS_Shutdown() == 0, "Close test database"); }

        Check(store.Read(root.RawData) == BrowserTrustState.Missing, "No trust before consent");
        store.Change(root.RawData, true);
        Check(store.Read(root.RawData) == BrowserTrustState.Installed, "Trust persisted");
        store.Change(root.RawData, true);
        Check(store.Read(other.RawData) == BrowserTrustState.Missing, "Same subject is not identity");
        store.Change(other.RawData, false);
        Check(store.Read(root.RawData) == BrowserTrustState.Installed, "Unrelated removal preserved trust");
        store.Change(root.RawData, false);
        Check(store.Read(root.RawData) == BrowserTrustState.Missing, "Trust removed");
        store.Change(root.RawData, false);

        // A user could have imported the same CA under their own nickname.
        Check(NSS_InitReadWrite("sql:" + path) == 0, "Reopen test database");
        try
        {
            nint slot = PK11_GetInternalKeySlot();
            Check(slot != 0, "Reopen slot");
            byte[] bytes = root.RawData;
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var der = new Item(0, pin.AddrOfPinnedObject(), (uint)bytes.Length);
                Check(PK11_ImportDERCert(slot, ref der, 0, "Existing user certificate", 0) == 0, "Seed independent entry");
            }
            finally { pin.Free(); PK11_FreeSlot(slot); }
        }
        finally { Check(NSS_Shutdown() == 0, "Close independent writer"); }
        foreach (bool install in new[] { true, false })
        {
            try { store.Change(root.RawData, install); throw new InvalidOperationException("Replaced a user certificate"); }
            catch (IOException) { }
            Check(store.Read(root.RawData) == BrowserTrustState.Conflict, "Preserve independent entry");
        }
        Console.WriteLine("PASS  NSS SQL database: discovery, TLS trust, identity, persistence, removal and foreign entries");
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Item(int Type, nint Data, uint Length);
    [DllImport("nss3", CallingConvention = CallingConvention.Cdecl)] private static extern int PK11_ImportDERCert(
        nint slot, ref Item der, nuint key, string nickname, int includeTrust);
    [DllImport("nss3", CallingConvention = CallingConvention.Cdecl)] private static extern int NSS_InitReadWrite([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport("nss3", CallingConvention = CallingConvention.Cdecl)] private static extern int NSS_Shutdown();
    [DllImport("nss3", CallingConvention = CallingConvention.Cdecl)] private static extern nint PK11_GetInternalKeySlot();
    [DllImport("nss3", CallingConvention = CallingConvention.Cdecl)] private static extern void PK11_FreeSlot(nint slot);
    [DllImport("nss3", CallingConvention = CallingConvention.Cdecl)] private static extern int PK11_InitPin(nint slot, nint securityOfficer, string pin);
}
