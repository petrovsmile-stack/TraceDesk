using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace TraceDesk.Avalonia;

internal static partial class MacCertificateKeychain
{
    // SecTrustSettings.h defines these keys as CFSTR literals, unlike the exported SecItem keys.
    private const string PolicyKey = "kSecTrustSettingsPolicy";
    private const string ResultKey = "kSecTrustSettingsResult";
    private const int UserDomain = 0, AdminDomain = 1, TrustRoot = 1, SInt32 = 3;

    internal sealed class TrustStore : IMacTrustStore
    {
        public MacTrustEntry Inspect(byte[] der)
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            bool present = false;
            var items = store.Certificates;
            try
            {
                foreach (var item in items)
                {
                    if (!item.RawDataMemory.Span.SequenceEqual(der)) continue;
                    if (item.HasPrivateKey) return new(MacTrustRule.Conflict);
                    present = true;
                }
            }
            finally { foreach (var item in items) item.Dispose(); }

            using var refs = new References();
            nint cert = refs.Certificate(der);
            // User overrides take precedence over admin settings. Never override an existing policy.
            if (refs.Settings(cert, AdminDomain) != 0) return new(MacTrustRule.Conflict);
            nint settings = refs.Settings(cert, UserDomain);
            if (settings == 0) return new(present ? MacTrustRule.CertificateOnly : MacTrustRule.Absent);
            if (!present) return new(MacTrustRule.Conflict);
            nint count = CFArrayGetCount(settings);
            if (count == 0) return new(MacTrustRule.OtherTrust); // An empty array grants unrestricted trust.
            if (count != 1) return new(MacTrustRule.Conflict);

            nint rule = CFArrayGetValueAtIndex(settings, 0);
            nint policy = CFDictionaryGetValue(rule, refs.Text(PolicyKey));
            nint result = CFDictionaryGetValue(rule, refs.Text(ResultKey));
            if (result != 0 && (CFNumberGetValue(result, SInt32, out int value) == 0 || value != TrustRoot))
                return new(MacTrustRule.Conflict);
            foreach (string key in new[] { "kSecTrustSettingsApplication", "kSecTrustSettingsPolicyString",
                "kSecTrustSettingsKeyUsage", "kSecTrustSettingsAllowedError" })
                if (CFDictionaryGetValue(rule, refs.Text(key)) != 0) return new(MacTrustRule.Conflict);
            if (policy == 0) return new(MacTrustRule.OtherTrust);
            nint properties = refs.Keep(SecPolicyCopyProperties(policy));
            nint oid = CFDictionaryGetValue(properties, Constant(securityLibrary, "kSecPolicyOid"));
            if (oid == 0 || CFEqual(oid, Constant(securityLibrary, "kSecPolicyAppleSSL")) == 0)
                return new(MacTrustRule.Conflict);

            Check(SecTrustSettingsCopyModificationDate(cert, UserDomain, out var date));
            return new(MacTrustRule.ServerTls, CFDateGetAbsoluteTime(refs.Keep(date)));
        }

        public void AddCertificate(byte[] der)
        {
            using var refs = new References();
            nint query = refs.Keep(Dictionary());
            Set(query, "kSecClass", Constant(securityLibrary, "kSecClassCertificate"));
            Set(query, "kSecValueRef", refs.Certificate(der));
            // No kSecUseKeychain override: use the logged-in user's default keychain.
            Check(SecItemAdd(query, 0));
        }

        public void SetServerTrust(byte[] der)
        {
            using var refs = new References();
            nint settings = refs.Keep(Dictionary());
            nint policy = refs.Keep(SecPolicyCreateSSL(1, 0));
            int result = TrustRoot;
            CFDictionarySetValue(settings, refs.Text(PolicyKey), policy);
            CFDictionarySetValue(settings, refs.Text(ResultKey), refs.Keep(CFNumberCreate(0, SInt32, ref result)));
            Authorize(SecTrustSettingsSetTrustSettings(refs.Certificate(der), UserDomain, settings));
        }

        public void RemoveTrust(byte[] der)
        {
            using var refs = new References();
            Authorize(SecTrustSettingsRemoveTrustSettings(refs.Certificate(der), UserDomain));
        }

        public void DeleteCertificate(byte[] der)
        {
            // CurrentUser/My maps to the user's default keychain on macOS.
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite | OpenFlags.OpenExistingOnly);
            using var certificate = X509CertificateLoader.LoadCertificate(der);
            store.Remove(certificate);
        }

        private static void Authorize(int status)
        {
            if (status == -128) throw new IOException("Изменение доверия отменено в macOS.");
            if (status is -25293 or -60005 or -60006) throw new IOException("macOS не подтвердила изменение доверия.");
            Check(status);
        }
    }

    private sealed class References : IDisposable
    {
        private readonly Stack<nint> owned = new();

        internal nint Keep(nint value)
        {
            if (value == 0) throw new IOException("Не удалось получить данные сертификата в macOS.");
            owned.Push(value);
            return value;
        }

        internal nint Text(string value) => Keep(CFStringCreateWithCString(0, value, 0x08000100));
        internal nint Certificate(byte[] der) =>
            Keep(SecCertificateCreateWithData(0, Keep(CFDataCreate(0, der, der.Length))));

        internal nint Settings(nint certificate, int domain)
        {
            int status = SecTrustSettingsCopyTrustSettings(certificate, domain, out var settings);
            if (status == ItemNotFound) return 0;
            Check(status);
            return settings == 0 ? 0 : Keep(settings);
        }

        public void Dispose()
        {
            while (owned.TryPop(out var value)) CFRelease(value);
        }
    }

    [DllImport(Security)] private static extern nint SecCertificateCreateWithData(nint allocator, nint data);
    [DllImport(Security)] private static extern nint SecPolicyCreateSSL(byte server, nint hostname);
    [DllImport(Security)] private static extern nint SecPolicyCopyProperties(nint policy);
    [DllImport(Security)] private static extern int SecTrustSettingsCopyTrustSettings(nint certificate, int domain, out nint settings);
    [DllImport(Security)] private static extern int SecTrustSettingsCopyModificationDate(nint certificate, int domain, out nint date);
    [DllImport(Security)] private static extern int SecTrustSettingsSetTrustSettings(nint certificate, int domain, nint settings);
    [DllImport(Security)] private static extern int SecTrustSettingsRemoveTrustSettings(nint certificate, int domain);
    [DllImport(Foundation)] private static extern nint CFDictionaryGetValue(nint dictionary, nint key);
    [DllImport(Foundation)] private static extern nint CFNumberCreate(nint allocator, nint type, ref int value);
    [DllImport(Foundation)] private static extern byte CFNumberGetValue(nint number, nint type, out int value);
    [DllImport(Foundation)] private static extern nint CFArrayGetCount(nint array);
    [DllImport(Foundation)] private static extern nint CFArrayGetValueAtIndex(nint array, nint index);
    [DllImport(Foundation)] private static extern double CFDateGetAbsoluteTime(nint date);
    [DllImport(Foundation)] private static extern byte CFEqual(nint left, nint right);
}
