using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace TraceDesk.Core;

/// <summary>A per-user debug CA, protected by DPAPI on Windows or an encrypted private key on Unix.</summary>
public sealed class Certificates : IDisposable
{
    private const int NteBadKeyState = unchecked((int)0x8009000B);
    private readonly string path;
    private readonly object gate = new();
    private X509Certificate2? authority;
    private bool disposed;

    public Certificates(string directory) : this(directory, !OperatingSystem.IsWindows()) { }

    internal Certificates(string directory, bool requiresPassphrase)
    {
        RequiresPassphrase = requiresPassphrase;
        path = Path.Combine(directory, requiresPassphrase ? "authority-encrypted.json" : "authority.dpapi");
    }

    public bool RequiresPassphrase { get; }
    public bool HasStoredAuthority => File.Exists(path);
    public bool IsReady { get { lock (gate) return !disposed && (!RequiresPassphrase || authority != null); } }

    public void Unlock(ReadOnlySpan<char> password)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (RequiresPassphrase && authority == null)
                authority = PortableAuthority.OpenOrCreate(path, password);
        }
    }

    public X509Certificate2 Root
    {
        get
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (RequiresPassphrase)
                    return authority ?? throw new InvalidOperationException("Разблокируйте сертификат TraceDesk для просмотра HTTPS.");
                return authority ??= ReadOrCreate();
            }
        }
    }

    public string ExportPublicCertificate() => Root.ExportCertificatePem();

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

    private readonly Dictionary<string, X509Certificate2> leaves = new(StringComparer.OrdinalIgnoreCase);

    private readonly Queue<string> leafOrder = new();
    public X509Certificate2 GetServerCertificate(string host)
    {
        lock (gate)
        {
            var signer = Root;
            if (leaves.TryGetValue(host, out var cached) && cached.NotAfter.ToUniversalTime() > DateTime.UtcNow.AddMinutes(2))
                return new X509Certificate2(cached);
            var leaf = CreateLeaf(host, signer);
            if (leaves.Remove(host, out cached)) cached.Dispose();
            else
            {
                if (leafOrder.Count == 128 && leaves.Remove(leafOrder.Dequeue(), out var oldest)) oldest.Dispose();
                leafOrder.Enqueue(host);
            }
            leaves[host] = leaf;
            return new X509Certificate2(leaf);
        }
    }

    private static X509Certificate2 CreateLeaf(string host, X509Certificate2 signer)
    {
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
        var withKey = leaf.CopyWithPrivateKey(key);
        if (!OperatingSystem.IsWindows()) return withKey;
        // Schannel needs a named key container for inbound TLS on Windows.
        using var namedSource = withKey;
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
            using var certificate = CreateRoot(key);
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

    internal static X509Certificate2 CreateRoot(ECDsa key)
    {
        var request = new CertificateRequest("CN=TraceDesk Local Debug CA", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(3));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob result);
    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob result);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr pointer);

    private byte[] Protect(byte[] data, bool encrypt)
    {
        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var input = new Blob { Size = data.Length, Data = pinned.AddrOfPinnedObject() };
            Blob result;
            var ok = encrypt ? CryptProtectData(ref input, null, 0, 0, 0, 1, out result) : CryptUnprotectData(ref input, 0, 0, 0, 0, 1, out result);
            if (!ok)
            {
                int error = Marshal.GetLastWin32Error();
                if (!encrypt && error == NteBadKeyState)
                {
                    throw new Win32Exception(error,
                        "Windows не смогла открыть закрытый ключ HTTPS-сертификата TraceDesk. "
                        + "Такое бывает, если файл ключа перенесли с другого компьютера или из другого профиля Windows.\n\n"
                        + $"Закройте TraceDesk и переименуйте файл, например в «authority.dpapi.bak».\n{Path.GetFullPath(path)}\n\n"
                        + "Запустите TraceDesk снова и установите доверие к сертификату для текущего пользователя. "
                        + "TraceDesk создаст новый сертификат.");
                }
                throw new Win32Exception(error);
            }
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

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            foreach (var leaf in leaves.Values) leaf.Dispose();
            leaves.Clear();
            leafOrder.Clear();
            authority?.Dispose();
            authority = null;
        }
    }
}
