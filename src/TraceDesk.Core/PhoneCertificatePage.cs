using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TraceDesk.Core;

internal static class PhoneCertificatePage
{
    internal const string Path = "/certificate";
    private const string CertificatePath = Path + "/TraceDesk-HTTPS.crt";
    private const string ProfilePath = Path + "/TraceDesk-HTTPS.mobileconfig";

    internal static Packet? TryServe(Uri url, string method, Certificates certificates)
    {
        if (!TraceSession.IsSampleOrigin(url) || url.AbsolutePath is not (Path or CertificatePath or ProfilePath))
            return null;

        if (method is not ("GET" or "HEAD"))
        {
            var response = Reply(405, "text/plain; charset=utf-8", "Разрешены GET и HEAD.");
            response.Headers.Add(new("Allow", "GET, HEAD"));
            return response;
        }

        if (!certificates.IsReady || !certificates.HasStoredAuthority)
            return Reply(503, "text/plain; charset=utf-8",
                "Откройте «Настройки… → HTTPS → Управление… → Установить на телефон…» в TraceDesk, чтобы подготовить сертификат.");

        byte[] certificate = certificates.Root.RawData;
        if (url.AbsolutePath == CertificatePath)
            return Reply(200, "application/x-x509-ca-cert", certificate, "TraceDesk-HTTPS.crt");
        if (url.AbsolutePath == ProfilePath)
            return Reply(200, "application/x-apple-aspen-config", AppleProfile(certificate), "TraceDesk-HTTPS.mobileconfig");

        var page = Reply(200, "text/html; charset=utf-8", $$"""
            <!doctype html>
            <html lang="ru">
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Сертификат HTTPS · TraceDesk</title>
            <style>
              :root { color-scheme: light dark; }
              body { font: 1rem/1.5 system-ui, sans-serif; max-width: 34rem; margin: 3rem auto; padding: 0 1.25rem; }
              h1 { font-size: 1.6rem; } h2 { font-size: 1.1rem; margin-top: 1.5rem; }
              a { display: inline-block; padding: .55rem .85rem; border: 1px solid currentColor; border-radius: .4rem; }
            </style>
            <main>
              <h1>Сертификат HTTPS TraceDesk</h1>
              <h2>Android</h2>
              <p><a href="{{CertificatePath}}">Скачать сертификат .crt</a></p>
              <p>Откройте настройки безопасности Android и установите файл как сертификат CA.</p>
              <h2>iPhone</h2>
              <p><a href="{{ProfilePath}}">Скачать профиль .mobileconfig</a></p>
              <p>Установите загруженный профиль в настройках. Затем включите доверие к TraceDesk в разделе «Основные → Об этом устройстве → Доверие сертификатам».</p>
            </main>
            </html>
            """);
        page.Headers.Add(new("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'"));
        return page;
    }

    private static Packet Reply(int status, string contentType, string text, string? filename = null)
        => Reply(status, contentType, Encoding.UTF8.GetBytes(text), filename);

    private static Packet Reply(int status, string contentType, byte[] body, string? filename = null)
    {
        var response = new Packet
        {
            Status = status, Body = body,
            Headers = [new("Content-Type", contentType), new("Content-Length", body.LongLength.ToString(CultureInfo.InvariantCulture)),
                new("Cache-Control", "no-store"), new("X-Content-Type-Options", "nosniff")]
        };
        if (filename != null) response.Headers.Add(new("Content-Disposition", $"attachment; filename=\"{filename}\""));
        return response;
    }

    private static string AppleProfile(byte[] certificate)
    {
        byte[] hash = SHA256.HashData(certificate);
        var profileId = new Guid(hash.AsSpan(0, 16));
        var payloadId = new Guid(hash.AsSpan(16, 16));
        var identifier = $"app.tracedesk.https.{profileId:D}";
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>PayloadType</key><string>Configuration</string>
              <key>PayloadVersion</key><integer>1</integer>
              <key>PayloadIdentifier</key><string>{identifier}</string>
              <key>PayloadUUID</key><string>{profileId:D}</string>
              <key>PayloadDisplayName</key><string>TraceDesk HTTPS</string>
              <key>PayloadContent</key>
              <array>
                <dict>
                  <key>PayloadType</key><string>com.apple.security.root</string>
                  <key>PayloadVersion</key><integer>1</integer>
                  <key>PayloadIdentifier</key><string>{identifier}.certificate</string>
                  <key>PayloadUUID</key><string>{payloadId:D}</string>
                  <key>PayloadDisplayName</key><string>TraceDesk HTTPS</string>
                  <key>PayloadCertificateFileName</key><string>TraceDesk-HTTPS.crt</string>
                  <key>PayloadContent</key><data>{Convert.ToBase64String(certificate)}</data>
                </dict>
              </array>
            </dict>
            </plist>
            """;
    }
}
