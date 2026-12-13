using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Net.Codecrete.QrCodeGenerator;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private static readonly FilePickerFileType CertificateFile = new("Сертификат X.509") { Patterns = ["*.crt"] };

    private SettingsSection CreateHttpsSettingsSection(Window dialog)
    {
        var editor = ToolEditorUi.Input(string.Join(Environment.NewLine, session.InspectHosts.Order(StringComparer.OrdinalIgnoreCase)),
            "Хосты для расшифровки HTTPS");
        editor.Name = "SettingsHttpsHosts";
        editor.AcceptsReturn = true;
        editor.MinLines = 5;
        editor.MaxLines = 12;
        editor.Watermark = "Имя хоста или IP-адрес";
        string? original = editor.Text;
        var error = ToolEditorUi.Note();
        error.IsVisible = false;
        editor.TextChanged += (_, _) => error.IsVisible = false;
        var status = ToolEditorUi.Note();
        status.Name = "HttpsCertificateStatus";
        int revision = 0;
        async void Refresh()
        {
            int current = ++revision;
            var certificates = session.Certificates;
            status.Text = certificates.IsReady ? "Сертификат доступен" :
                certificates.HasStoredAuthority ? "Сертификат заблокирован" : "Сертификат ещё не создан";
            if (BrowserTrust == null || !certificates.IsReady) return;
            status.Text = "Проверяем доверие…";
            var result = await ReadBrowserTrust(BrowserTrust, certificates.Root.RawData);
            if (revision == current) status.Text = result.Message;
        }
        status.AttachedToVisualTree += (_, _) => Refresh();
        var manage = ToolEditorUi.Button("Управление…", async () =>
        {
            await ShowCertificateSettings(dialog);
            Refresh();
        });
        manage.Name = "ManageHttpsCertificate";
        AutomationProperties.SetName(manage, "Управление сертификатом HTTPS");
        var certificate = SettingsPair(new StackPanel { Spacing = 4, Children = { SettingsHeading("Сертификат HTTPS"), status } },
            manage, "*,Auto");
        var content = new StackPanel
        {
            Spacing = 13, Children =
            {
                certificate, ToolEditorUi.Note("Изменения сертификата применяются отдельно от настроек."), SettingsDivider(),
                SettingsHeading("Хосты для расшифровки HTTPS"), editor, error,
                ToolEditorUi.Note("Укажите точные имена хостов или IP-адреса по одному на строку. Для остальных HTTPS-соединений в журнале будет виден только CONNECT.")
            }
        };
        bool Validate()
        {
            foreach (var host in SettingsHosts(editor))
                try { TraceSession.NormalizeInspectHost(host); }
                catch (Exception ex) when (ex is ArgumentException or FormatException)
                {
                    ToolEditorUi.Message(error, $"«{host}» — {ex.Message}", "Error");
                    error.IsVisible = true;
                    global::Avalonia.Threading.Dispatcher.UIThread.Post(() => editor.Focus());
                    return false;
                }
            return true;
        }
        void Save()
        {
            session.SetInspectHosts(SettingsHosts(editor));
            original = editor.Text;
        }
        return new(content, () => editor.Text != original, Validate, Save, manage);
    }

    private ContextMenu CreateHttpsHostMenu(string host)
    {
        var pin = Command("Закрепить хост", () => TogglePinnedHost(host), "Pin");
        var include = Command("Включить хост в журнал", () => MarkJournalHost(host, true), "Add");
        var exclude = Command("Исключить хост из журнала", () => MarkJournalHost(host, false), "Close");
        var menu = new ContextMenu();
        menu.Opening += (_, _) =>
        {
            pin.Header = journalConfig.PinnedHosts.Contains(host, StringComparer.OrdinalIgnoreCase) ? "Открепить хост" : "Закрепить хост";
            include.Header = journalConfig.IncludeHosts.Contains(host, StringComparer.OrdinalIgnoreCase)
                ? "Убрать хост из списка включения" : "Включить хост в журнал";
            exclude.Header = journalConfig.ExcludeHosts.Contains(host, StringComparer.OrdinalIgnoreCase)
                ? "Убрать хост из списка исключения" : "Исключить хост из журнала";
            menu.ItemsSource = new Control[]
            {
                pin, include, exclude, new Separator(), InspectHostCommand(host), new Separator(), CreateHostCountsMenuItem()
            };
        };
        return menu;
    }

    private MenuItem InspectHostCommand(string host)
    {
        bool enabled = session.InspectHosts.Contains(host);
        return Command(enabled ? "Выключить просмотр HTTPS для хоста" : "Включить просмотр HTTPS для хоста",
            () => ToggleHostInspection(host), enabled ? "Lock" : "Unlock");
    }

    private MenuItem CreateJournalInspectHostMenu(string host)
    {
        var toggle = new MenuItem
        {
            Header = "Просмотр HTTPS", ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = session.InspectHosts.Contains(host)
        };
        toggle.Click += (_, _) => ToggleHostInspection(host);
        return Submenu("HTTPS для хоста", "Lock", new MenuItem { Header = host, IsEnabled = false }, toggle);
    }

    private void ToggleHostInspection(string host) => Run(() => session.SetInspectHost(host, !session.InspectHosts.Contains(host)));

    private async void OpenHttpsCertificates(object? sender, RoutedEventArgs e) => await ShowCertificateSettings();

    private async Task ShowCertificateSettings(Window? dialogOwner = null)
    {
        var certificates = session.Certificates;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var unlock = new Button { Classes = { "tool" } };
        var export = new Button { Content = "Экспортировать открытый сертификат…", Classes = { "tool" } };
        var phone = new Button { Content = "Установить на телефон…", Classes = { "tool" } };
        var form = new StackPanel { Width = 460, Spacing = 8 };
        form.Children.Add(status);
        if (certificates.RequiresPassphrase) form.Children.Add(unlock);
        form.Children.Add(export);
        form.Children.Add(phone);
        Action? refreshTrust = null;
        if (BrowserTrust != null)
            refreshTrust = AddBrowserTrustControls(form, BrowserTrust);
        else if (OperatingSystem.IsWindows())
        {
            var install = new Button { Content = "Установить доверие для текущего пользователя", Classes = { "tool" } };
            var remove = new Button { Content = "Удалить доверие к сертификату TraceDesk", Classes = { "tool" } };
            install.Click += (_, _) => SetTrust(certificates.InstallTrust, "Доверие установлено.");
            remove.Click += (_, _) => SetTrust(certificates.RemoveTrust, "Доверие удалено.");
            form.Children.Add(install);
            form.Children.Add(remove);
        }
        form.Children.Add(message);

        void SetMessage(string text, bool error = false)
        {
            message.Text = text;
            message.IsVisible = true;
            message.Foreground = Application.Current!.Resources[error ? "Error" : "Muted"] as IBrush;
        }

        void Refresh()
        {
            bool ready = certificates.IsReady;
            unlock.Content = certificates.HasStoredAuthority ? "Разблокировать сертификат…" : "Создать сертификат…";
            unlock.IsVisible = !ready;
            export.IsEnabled = ready;
            phone.IsEnabled = ready;
            status.Text = ready && BrowserTrust != null ? "Сертификат доступен для расшифровки HTTPS." : ready
                ? "Для просмотра HTTPS доверьте открытый сертификат TraceDesk в тестовом клиенте."
                : certificates.HasStoredAuthority ? "Разблокируйте сертификат для просмотра HTTPS. Ключ хранится в зашифрованном виде."
                : "Создайте сертификат для просмотра HTTPS. Ключ будет храниться в зашифрованном виде.";
            refreshTrust?.Invoke();
        }

        void SetTrust(Action change, string confirmation)
        {
            try
            {
                change();
                SetMessage(confirmation);
            }
            catch (Exception ex) when (ex is CryptographicException or UnauthorizedAccessException or IOException or System.ComponentModel.Win32Exception)
            {
                SetMessage(ex.Message, true);
            }
        }

        unlock.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(form) is not Window owner) return;
            try
            {
                if (!await UnlockHttpsCertificate(owner)) return;
                SetMessage("Сертификат разблокирован для текущего запуска.");
                Refresh();
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                SetMessage(ex is CryptographicException
                    ? "Проверьте пароль сертификата. Если пароль верный, проверьте файл ключа."
                    : ex.Message, true);
            }
        };
        export.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(form) is not Window owner) return;
            try
            {
                var file = await owner.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Экспорт сертификата HTTPS",
                    SuggestedFileName = "TraceDesk-HTTPS.crt",
                    DefaultExtension = "crt",
                    FileTypeChoices = [CertificateFile]
                });
                if (file is null) return;
                string pem = certificates.ExportPublicCertificate();
                await using var stream = await file.OpenWriteAsync();
                if (stream.CanSeek) stream.SetLength(0);
                await using var writer = new StreamWriter(stream);
                await writer.WriteLineAsync(pem);
                SetMessage("Открытый сертификат экспортирован.");
            }
            catch (Exception ex) when (ex is CryptographicException or InvalidOperationException or UnauthorizedAccessException or IOException or System.ComponentModel.Win32Exception)
            {
                SetMessage(ex.Message, true);
            }
        };
        phone.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(form) is not Window owner) return;
            try { await ShowPhoneCertificate(owner); }
            catch (Exception ex) when (ex is CryptographicException or InvalidOperationException or UnauthorizedAccessException or IOException or System.ComponentModel.Win32Exception)
            {
                SetMessage(ex.Message, true);
            }
        };
        Refresh();
        await Dialog("Сертификат HTTPS", form, owner: dialogOwner);
    }

    private async Task ShowPhoneCertificate(Window owner)
    {
        // Prepare the authority here so opening the download URL never creates a key.
        _ = session.Certificates.Root;
        const string url = TraceSession.PhoneCertificateUrl;
        var qr = QrCode.EncodeText(url, QrCode.Ecc.Medium);
        using var png = new MemoryStream(qr.ToPngBitmap(6, 4), writable: false);
        using var bitmap = new Bitmap(png);
        var image = new Image { Source = bitmap, Width = 222, Height = 222, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(image, "QR-код ссылки на сертификат TraceDesk");
        var link = new TextBox { Text = url, IsReadOnly = true, Classes = { "input" } };
        AutomationProperties.SetName(link, "Ссылка на сертификат TraceDesk");
        var status = ToolEditorUi.Note();
        status.IsVisible = false;
        var copy = ToolEditorUi.Button("Скопировать ссылку", async () =>
        {
            try
            {
                if (owner.Clipboard is not { } clipboard) return;
                await clipboard.SetTextAsync(url);
                ToolEditorUi.Message(status, "Ссылка скопирована.", "Muted");
            }
            catch (Exception ex) { ToolEditorUi.Message(status, ex.Message, "Error"); }
        });
        var proxyHint = NetworkProxyAddress is { } address
            ? $"Укажите {address} в настройках ручного прокси Wi-Fi на телефоне."
            : "Выберите IPv4 компьютера в «Настройки → Подключение → Доступ по локальной сети» и сохраните. Запустите захват заново и настройте ручной прокси Wi-Fi на телефоне.";
        var pane = new StackPanel { Width = 410, Spacing = 8, Children =
        {
            ToolEditorUi.Note(proxyHint), image,
            ToolEditorUi.Note("Когда телефон подключён через прокси TraceDesk, отсканируйте QR-код или откройте ссылку на телефоне."), link, copy, status
        }};
        await Dialog("Установить сертификат на телефон", pane, owner: owner);
    }

    private async Task<bool> StartCaptureWithHttps(Window? owner = null)
    {
        if (session.Running) return true;
        if (!session.Certificates.IsReady && session.InspectHosts.Count > 0 &&
            !await UnlockHttpsCertificate(owner ?? this, startingCapture: true)) return false;
        if (closing) return false;
        IPAddress? networkAddress = settings.NetworkAddress is { } address ? IPAddress.Parse(address) : null;
        try { session.Start(settings.Port, networkAddress); }
        catch (SocketException ex) when (networkAddress != null)
        {
            throw new InvalidOperationException(
                $"Не удалось запустить прокси на порту {settings.Port} с доступом через {networkAddress}. " +
                $"Проверьте порт и адрес в «Настройки → Подключение». {ex.Message}", ex);
        }
        return true;
    }

    private Task<bool> UnlockHttpsCertificate(Window owner, bool startingCapture = false) =>
        RequestCertificateUnlock(owner, session.Certificates, password => session.UnlockCertificates(password),
            certificatePasswords, startingCapture);

    internal async Task<bool> RequestCertificateUnlock(Window owner, Certificates certificates, Action<string> unlock,
        CertificatePasswordStore? store, bool startingCapture)
    {
        string? hint = null;
        if (certificates.IsReady) return true;
        if (store != null && certificates.HasStoredAuthority && (startingCapture || OperatingSystem.IsLinux()))
        {
            try
            {
                var saved = await Task.Run(store.Read);
                if (closing) return false;
                if (!string.IsNullOrEmpty(saved)) await Task.Run(() => unlock(saved));
            }
            catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException)
            {
                hint = "Не удалось разблокировать сертификат сохранённым паролем. Введите пароль вручную.";
            }
        }
        while (!closing && !certificates.IsReady)
        {
            try { return await PromptForCertificatePassword(owner, !certificates.HasStoredAuthority, unlock, store, startingCapture, hint); }
            catch (CryptographicException) when (startingCapture)
            {
                hint = "Не удалось открыть ключ. Проверьте пароль сертификата.";
            }
        }
        return !closing;
    }

    private async Task<bool> PromptForCertificatePassword(Window owner, bool create, Action<string> unlock,
        CertificatePasswordStore? store, bool startingCapture, string? hint)
    {
        var password = new TextBox { PasswordChar = '●', Watermark = "Пароль сертификата", Classes = { "input" } };
        var confirmation = new TextBox { PasswordChar = '●', Watermark = "Повторите пароль", Classes = { "input" } };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        error.Foreground = Application.Current!.Resources["Error"] as IBrush;
        var form = new StackPanel { Width = 360, Spacing = 8 };
        if (startingCapture)
            form.Children.Add(ToolEditorUi.Note("Для просмотра запросов к выбранным HTTPS-хостам нужен сертификат. Без расшифровки будут видны только соединения CONNECT."));
        form.Children.Add(password);
        if (create) form.Children.Add(confirmation);
        var remember = new CheckBox { Name = "RememberCertificatePassword", Content = store?.RememberLabel };
        if (store != null) form.Children.Add(remember);
        form.Children.Add(error);
        bool skip = false;
        if (startingCapture)
        {
            var skipButton = new Button { Content = "Начать без расшифровки HTTPS", Classes = { "tool" } };
            skipButton.Click += (_, _) => { skip = true; (TopLevel.GetTopLevel(form) as Window)?.Close(true); };
            form.Children.Add(skipButton);
        }
        string title = create ? "Создать сертификат HTTPS" : "Разблокировать сертификат HTTPS";
        void SetError(string text)
        {
            error.Text = text;
            error.IsVisible = true;
        }
        if (hint != null) SetError(hint);
        if (!await Dialog(title, form, create ? "Создать" : "Разблокировать", owner, () =>
        {
            if (string.IsNullOrWhiteSpace(password.Text)) SetError("Введите пароль сертификата.");
            else if (create && password.Text != confirmation.Text) SetError("Пароли должны совпадать.");
            else return true;
            return false;
        })) return false;
        if (skip) return true;

        string secret = password.Text!;
        password.Text = confirmation.Text = "";
        await Task.Run(() => unlock(secret));
        if (store != null && remember.IsChecked == true)
        {
            try { await Task.Run(() => store.Save(secret)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                string message = ex is IOException ? ex.Message : "Проверьте доступ к системной связке ключей.";
                var note = ToolEditorUi.Note($"Сертификат разблокирован для этого сеанса. {message}");
                note.Width = 360;
                if (!closing) await Dialog("Пароль не сохранён", note, owner: owner);
            }
        }
        return true;
    }
}
