using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace TraceDesk.Core;

internal static class PortableAuthority
{
    private sealed record StoredAuthority(byte[] Certificate, byte[] PrivateKey);
    private static readonly PbeParameters Encryption = new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000);

    internal static X509Certificate2 OpenOrCreate(string path, ReadOnlySpan<char> password)
    {
        if (password.IsEmpty) throw new ArgumentException("Введите пароль сертификата.");
        if (!File.Exists(path)) Create(path, password);
        using var file = File.OpenRead(path);
        var stored = JsonSerializer.Deserialize<StoredAuthority>(file)
            ?? throw new CryptographicException("Файл сертификата повреждён.");
        using var key = ECDsa.Create();
        key.ImportEncryptedPkcs8PrivateKey(password, stored.PrivateKey, out int bytesRead);
        if (bytesRead != stored.PrivateKey.Length) throw new CryptographicException("Файл ключа повреждён.");
        using var certificate = X509CertificateLoader.LoadCertificate(stored.Certificate);
        return certificate.CopyWithPrivateKey(key);
    }

    private static void Create(string path, ReadOnlySpan<char> password)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Certificates.CreateRoot(key);
        var stored = new StoredAuthority(certificate.RawData, key.ExportEncryptedPkcs8PrivateKey(password, Encryption));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(temporary, options)) JsonSerializer.Serialize(file, stored);
            try { File.Move(temporary, path); }
            catch (IOException) when (File.Exists(path)) { }
        }
        finally { File.Delete(temporary); }
    }
}
