using Avalonia.Controls;
using Avalonia.Layout;
using System.Security.Cryptography;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    internal IBrowserTrust? BrowserTrust { get; init; }

    private static IBrowserTrust? CreateBrowserTrust(string storageDirectory)
    {
        if (OperatingSystem.IsMacOS())
            return new MacBrowserTrust(storageDirectory, new MacCertificateKeychain.TrustStore());
        if (OperatingSystem.IsLinux())
            return new LinuxBrowserTrust(LinuxBrowserTrust.ResolveDirectory(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable("XDG_DATA_HOME")));
        return null;
    }

    private static bool TrustError(Exception ex) => ex is IOException or UnauthorizedAccessException or CryptographicException or
        DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

    private static string TrustErrorText(IBrowserTrust store, Exception ex) => ex switch
    {
        IOException => ex.Message,
        _ when store.Kind == BrowserTrustStore.MacKeychain =>
            "Не удалось получить доступ к «Связке ключей». Проверьте, разблокирована ли она, или импортируйте открытый сертификат вручную.",
        DllNotFoundException or EntryPointNotFoundException or BadImageFormatException =>
            "Библиотека NSS недоступна. В Ubuntu проверьте пакет libnss3 или импортируйте открытый сертификат вручную.",
        UnauthorizedAccessException => "Нет доступа к хранилищу NSS текущего пользователя.",
        _ => ex.Message
    };

    private static async Task<(BrowserTrustState? State, string Message)> ReadBrowserTrust(IBrowserTrust store, byte[] der)
    {
        bool mac = store.Kind == BrowserTrustStore.MacKeychain;
        try
        {
            var state = await Task.Run(() => store.Read(der));
            return (state, state switch
            {
                BrowserTrustState.Missing when mac => "Доверие в macOS не установлено.",
                BrowserTrustState.Installed when mac => "Доверие для HTTPS в macOS установлено.",
                BrowserTrustState.External when mac => "Доверие настроено вне TraceDesk. Управляйте им в «Связке ключей».",
                BrowserTrustState.Conflict when mac => "Сертификат или его настройки уже есть в macOS. Проверьте их в «Связке ключей».",
                BrowserTrustState.Missing => "Доверие в NSS не установлено.",
                BrowserTrustState.Installed => "Доверие в NSS установлено.",
                BrowserTrustState.External => "Доверие в NSS установлено вне TraceDesk. Управляйте им в браузере.",
                _ => "В NSS есть другая запись или другие настройки доверия. Проверьте сертификаты браузера."
            });
        }
        catch (Exception ex) when (TrustError(ex)) { return (null, TrustErrorText(store, ex)); }
    }

    private Action AddBrowserTrustControls(StackPanel form, IBrowserTrust store)
    {
        bool mac = store.Kind == BrowserTrustStore.MacKeychain;
        string installLabel = mac ? "Установить доверие для HTTPS" : "Установить доверие для браузеров";
        var status = Note();
        status.Name = "BrowserTrustStatus";
        var feedback = Note();
        feedback.IsVisible = false;
        var change = Button(installLabel, null);
        change.Name = "ChangeBrowserTrust";
        var refresh = Button("Проверить", null);
        refresh.Name = "RefreshBrowserTrust";
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6,
            Children = { change, refresh } };
        var section = new StackPanel
        {
            Spacing = 6, Children =
            {
                SettingsDivider(), SettingsHeading(mac ? "Связка ключей macOS" : "Brave и Chromium"), status, actions, feedback,
                Note(mac
                    ? "Доверие действует в приложениях, которые используют Связку ключей текущего пользователя. macOS запросит подтверждение."
                    : "Доверие действует для всех приложений с общим хранилищем NSS. Браузерам из Snap или Flatpak может потребоваться ручной импорт.")
            }
        };
        form.Children.Add(section);

        bool busy = false;
        BrowserTrustState? state = null;
        async Task Update(bool apply = false)
        {
            if (busy) return;
            section.IsVisible = session.Certificates.IsReady;
            if (!section.IsVisible) return;
            busy = true;
            actions.IsEnabled = false;
            feedback.IsVisible = false;
            try
            {
                byte[] der = session.Certificates.Root.RawData;
                if (apply)
                {
                    if (state is not (BrowserTrustState.Installed or BrowserTrustState.Missing) ||
                        TopLevel.GetTopLevel(form) is not Window owner) return;
                    bool install = state == BrowserTrustState.Missing;
                    string clients = mac ? "Приложения, использующие настройки доверия macOS," : "Приложения с этим хранилищем NSS";
                    var warning = Note(install
                        ? $"{clients} будут доверять сертификатам сайтов, подписанным TraceDesk. Доверие распространяется на все сайты, включая те, для которых расшифровка выключена."
                        : "TraceDesk удалит свой сертификат из хранилища текущего пользователя. При включённой расшифровке браузер может отклонять HTTPS-соединения.");
                    string fingerprint = Convert.ToHexString(SHA256.HashData(der));
                    var details = new StackPanel
                    {
                        Width = 430, Spacing = 10, Children =
                        {
                            warning, Note($"Хранилище текущего пользователя\n{store.Location}"),
                            Note($"TraceDesk Local Debug CA · SHA-256\n{fingerprint[..32]}\n{fingerprint[32..]}")
                        }
                    };
                    if (!await Dialog(install ? "Доверять сертификату TraceDesk?" : "Удалить доверие к TraceDesk?",
                        details, install ? "Установить доверие" : "Удалить доверие", owner) || closing) return;
                    status.Text = mac ? "Ожидаем подтверждения macOS…" : "Обновляем доверие в NSS…";
                    try
                    {
                        await Task.Run(() => store.Change(der, install));
                        Message(feedback, "Полностью закройте и снова откройте браузер.");
                    }
                    catch (Exception ex) when (TrustError(ex)) { Message(feedback, TrustErrorText(store, ex), "Error"); }
                    feedback.IsVisible = true;
                }

                status.Text = "Проверяем доверие…";
                var result = await ReadBrowserTrust(store, der);
                state = result.State;
                status.Text = result.Message;
                change.IsVisible = state is BrowserTrustState.Missing or BrowserTrustState.Installed;
                change.Content = state == BrowserTrustState.Installed
                    ? "Удалить доверие к сертификату TraceDesk" : installLabel;
            }
            finally
            {
                actions.IsEnabled = true;
                busy = false;
            }
        }
        change.Click += async (_, _) => await Update(true);
        refresh.Click += async (_, _) => await Update();
        return () => _ = Update();
    }
}
