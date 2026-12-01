using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace TraceDesk.Core;

/// <summary>A per-user debug CA. The private key is persisted only in a DPAPI-protected envelope.</summary>
public sealed class Certificates : IDisposable
{
    private readonly string path;
    private readonly object gate = new();
    private X509Certificate2? authority;

    public Certificates(string directory) => path = Path.Combine(directory, "authority.dpapi");

    public X509Certificate2 Root
    {
        get
        {
            lock (gate)
                return authority ??= ReadOrCreate();
        }
    }

    public void InstallTrust()
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        using var publicCertificate = X509CertificateLoader.LoadCertificate(Root.RawData);
        store.Add(publicCertificate);
    }

    public void RemoveTrust()
    {
        if (!File.Exists(path)) return;
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        foreach (var certificate in store.Certificates.Find(X509FindType.FindByThumbprint, Root.Thumbprint, false))
        {
            using (certificate) store.Remove(certificate);
        }
    }

    public X509Certificate2 GetServerCertificate(string host)
    {
        var signer = Root;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=TraceDesk Debug Endpoint", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        if (IPAddress.TryParse(host, out var ip)) names.AddIpAddress(ip);
        else names.AddDnsName(host);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        var until = DateTimeOffset.UtcNow.AddDays(14);
        var signerEnd = new DateTimeOffset(signer.NotAfter.ToUniversalTime());
        using var leaf = request.Create(signer, DateTimeOffset.UtcNow.AddMinutes(-2), until < signerEnd ? until : signerEnd, RandomNumberGenerator.GetBytes(16));
        using var withKey = leaf.CopyWithPrivateKey(key);
        // Schannel needs a named key container for inbound TLS on Windows.
        var pfx = withKey.Export(X509ContentType.Pfx);
        try { return X509CertificateLoader.LoadPkcs12(pfx, (string?)null, X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    private X509Certificate2 ReadOrCreate()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path))
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=TraceDesk Local Debug CA", key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(3));
            var pfx = certificate.Export(X509ContentType.Pfx);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, Protect(pfx, true));
                try { File.Move(temp, path); } catch (IOException) when (File.Exists(path)) { }
            }
            finally { CryptographicOperations.ZeroMemory(pfx); File.Delete(temp); }
        }
        var clear = Protect(File.ReadAllBytes(path), false);
        try { return X509CertificateLoader.LoadPkcs12(clear, (string?)null, X509KeyStorageFlags.EphemeralKeySet); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob result);
    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob result);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr pointer);

    private static byte[] Protect(byte[] data, bool encrypt)
    {
        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var input = new Blob { Size = data.Length, Data = pinned.AddrOfPinnedObject() };
            Blob result;
            var ok = encrypt ? CryptProtectData(ref input, null, 0, 0, 0, 1, out result) : CryptUnprotectData(ref input, 0, 0, 0, 0, 1, out result);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var bytes = new byte[result.Size];
                Marshal.Copy(result.Data, bytes, 0, bytes.Length);
                if (!encrypt) Marshal.Copy(new byte[result.Size], 0, result.Data, result.Size);
                return bytes;
            }
            finally { LocalFree(result.Data); }
        }
        finally { pinned.Free(); }
    }

    public void Dispose() { lock (gate) authority?.Dispose(); }
}
