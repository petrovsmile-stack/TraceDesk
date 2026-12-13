using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace TraceDesk.Core;

// Only the public DER of the active TraceDesk CA is passed to the user's Chromium NSS database.
internal sealed class LinuxBrowserTrust(string directory) : IBrowserTrust
{
    private static readonly object Gate = new();
    public BrowserTrustStore Kind => BrowserTrustStore.Nss;
    public string Location { get; } = directory;

    internal static string ResolveDirectory(string home, string? dataHome)
    {
        if (!Path.IsPathFullyQualified(home)) return "";
        string legacy = Path.Combine(home, ".pki", "nssdb");
        if (Directory.Exists(legacy)) return legacy;
        string data = !string.IsNullOrEmpty(dataHome) && Path.IsPathFullyQualified(dataHome)
            ? dataHome : Path.Combine(home, ".local", "share");
        return Path.Combine(data, "pki", "nssdb");
    }

    public BrowserTrustState Read(byte[] certificate) => Access(certificate, null);

    public void Change(byte[] certificate, bool install)
    {
        lock (Gate)
        {
            Access(certificate, install);
            // Reopen read-only so a successful result reflects the persisted trust, not the NSS cache.
            if (Read(certificate) != (install ? BrowserTrustState.Installed : BrowserTrustState.Missing))
                throw new IOException("Не удалось подтвердить изменение доверия в NSS. Проверьте сертификаты браузера.");
        }
    }

    private BrowserTrustState Access(byte[] certificate, bool? install)
    {
        if (Location.Length == 0 || !File.Exists(Path.Combine(Location, "cert9.db")) ||
            !File.Exists(Path.Combine(Location, "key4.db")))
            throw new IOException("Хранилище NSS не найдено. Откройте Brave или Chromium и повторите проверку. Для браузера с отдельным хранилищем импортируйте открытый сертификат вручную.");

        // NSS has a process-wide default database. Never reuse another component's context.
        lock (Gate)
        {
            if (NSS_IsInitialized() != 0) throw new IOException("Хранилище NSS уже используется другим компонентом TraceDesk.");
            const uint readOnly = 1, noModuleDb = 4, noRootInit = 16;
            uint flags = noModuleDb | noRootInit | (install == null ? readOnly : 0);
            nint context = NSS_InitContext("sql:" + Location, "", "", "secmod.db", 0, flags);
            if (context == 0) throw Failure("открыть хранилище");
            try
            {
                var database = CERT_GetDefaultCertDB();
                if (database == 0) throw Failure("получить хранилище");
                string nickname = "TraceDesk " + Convert.ToHexString(SHA256.HashData(certificate));
                var pin = GCHandle.Alloc(certificate, GCHandleType.Pinned);
                try
                {
                    var der = new Item(0, pin.AddrOfPinnedObject(), (uint)certificate.Length);
                    return Apply(database, nickname, certificate, ref der, install);
                }
                finally { pin.Free(); }
            }
            finally
            {
                if (NSS_ShutdownContext(context) != 0) throw Failure("закрыть хранилище");
            }
        }
    }

    private static BrowserTrustState Apply(nint db, string nickname, byte[] certificate, ref Item der, bool? install)
    {
        // Request Chromium's C,, flags for TLS servers only.
        if (CERT_DecodeTrustString(out var expected, "C,,") != 0) throw Failure("определить параметры доверия");
        nint named = CERT_FindCertByNickname(db, nickname);
        nint existing = named != 0 ? named : CERT_FindCertByDERCert(db, ref der);
        try
        {
            var state = BrowserTrustState.Missing;
            if (existing != 0)
            {
                state = BrowserTrustState.Conflict;
                if (Matches(existing, certificate) && CERT_GetCertTrust(existing, out var actual) == 0 &&
                    (actual.Ssl & expected.Ssl) == expected.Ssl)
                {
                    // NSS can add the legacy CERTDB_NS_TRUSTED_CA flag when reopening the database.
                    const uint nsTrustedCa = 1u << 5;
                    bool standard = new Trust(actual.Ssl & ~nsTrustedCa, actual.Email, actual.Signing) == expected;
                    state = named != 0 && standard ? BrowserTrustState.Installed : BrowserTrustState.External;
                }
            }
            if (install == null) return state;
            if (state is BrowserTrustState.External or BrowserTrustState.Conflict)
                throw new IOException("Запись NSS создана или изменена вне TraceDesk. Управляйте ей в браузере.");
            if (install.Value == (state == BrowserTrustState.Installed)) return state;
            if (install.Value)
                Import(db, nickname, certificate, ref der, ref expected);
            else if (SEC_DeletePermCertificate(existing) != 0)
                throw Failure("удалить сертификат");
            return state;
        }
        finally { if (existing != 0) CERT_DestroyCertificate(existing); }
    }

    private static void Import(nint db, string nickname, byte[] certificate, ref Item der, ref Trust trust)
    {
        nint slot = PK11_GetInternalKeySlot();
        if (slot == 0) throw Failure("открыть хранилище пользователя");
        try
        {
            if (PK11_NeedLogin(slot) != 0)
                throw new IOException("Для доступа к NSS требуется вход. Импортируйте открытый сертификат в браузере.");
            if (PK11_ImportDERCert(slot, ref der, 0, nickname, 0) != 0) throw Failure("добавить сертификат");
        }
        finally { PK11_FreeSlot(slot); }

        nint added = CERT_FindCertByNickname(db, nickname);
        if (added == 0) throw Failure("найти добавленный сертификат");
        try
        {
            if (!Matches(added, certificate)) throw new IOException("Сертификат в NSS не совпадает с сертификатом TraceDesk.");
            if (CERT_ChangeCertTrust(db, added, ref trust) != 0)
            {
                var error = Failure("установить доверие");
                if (SEC_DeletePermCertificate(added) != 0) throw Failure("отменить добавление сертификата");
                throw error;
            }
        }
        finally { CERT_DestroyCertificate(added); }
    }

    private static bool Matches(nint cert, byte[] expected)
    {
        if (CERT_GetCertificateDer(cert, out var der) != 0) throw Failure("прочитать сертификат");
        if (der.Length != expected.Length) return false;
        var bytes = new byte[expected.Length];
        Marshal.Copy(der.Data, bytes, 0, bytes.Length);
        return bytes.AsSpan().SequenceEqual(expected);
    }

    private static IOException Failure(string action) => new($"Не удалось {action} в NSS (код {PORT_GetError()}).");

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Item(int Type, nint Data, uint Length);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Trust(uint Ssl, uint Email, uint Signing);

    private const string Nss = "nss3";
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern int NSS_IsInitialized();
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern nint NSS_InitContext(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string config, string certPrefix, string keyPrefix, string module, nint parameters, uint flags);
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern int NSS_ShutdownContext(nint context);
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern int PORT_GetError();
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern nint CERT_GetDefaultCertDB();
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern nint CERT_FindCertByDERCert(nint db, ref Item der);
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern nint CERT_FindCertByNickname(nint db, string nickname);
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern int CERT_GetCertificateDer(nint cert, out Item der);
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern int CERT_DecodeTrustString(out Trust trust, string flags);
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern int CERT_GetCertTrust(nint cert, out Trust trust);
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern int CERT_ChangeCertTrust(nint db, nint cert, ref Trust trust);
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern int SEC_DeletePermCertificate(nint cert);
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern void CERT_DestroyCertificate(nint cert);
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern nint PK11_GetInternalKeySlot();
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern void PK11_FreeSlot(nint slot);
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern int PK11_NeedLogin(nint slot);
    [DllImport(Nss, CallingConvention = CallingConvention.Cdecl)] private static extern int PK11_ImportDERCert(
        nint slot, ref Item der, nuint key, string nickname, int includeTrust);
}
