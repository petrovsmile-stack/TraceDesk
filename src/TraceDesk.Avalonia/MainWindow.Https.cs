using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using System.Security.Cryptography;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private static readonly FilePickerFileType CertificateFile = new("Сертификат X.509") { Patterns = ["*.crt"] };

    private void UpdateHttpsState()
    {
        int hosts = session.InspectHosts.Count;
        HttpsState.IsVisible = hosts > 0;
        HttpsState.Content = session.Certificates.IsReady ? $"HTTPS · {hosts}" : "HTTPS · сертификат заблокирован";
    }

    private async void EditHttpsHosts(object? sender, RoutedEventArgs e)
    {
        var editor = new TextBox
        {
            Text = string.Join(Environment.NewLine, session.InspectHosts.Order(StringComparer.OrdinalIgnoreCase)),
            AcceptsReturn = true, MinLines = 6, MaxLines = 14, Classes = { "input" },
            Watermark = "Имя хоста или IP-адрес"
        };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        error.Foreground = Application.Current!.Resources["Error"] as IBrush;
        var fields = new StackPanel
        {
            Width = 430, Spacing = 8, Children =
            {
                new TextBlock
                {
                    Text = "Укажите точные имена хостов или IP-адреса, по одному на строку. Для остальных HTTPS-соединений журнал покажет CONNECT.",
                    TextWrapping = TextWrapping.Wrap
                },
                editor,
                error
            }
        };
        if (await Dialog("HTTPS-хосты", fields, "Сохранить", validate: () =>
        {
            try
            {
                var hosts = (editor.Text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                session.SetInspectHosts(hosts);
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                error.Text = ex.Message;
                error.IsVisible = true;
                return false;
            }
        }))
            UpdateHttpsState();
    }

    private ContextMenu CreateHttpsHostMenu(string host)
    {
        var command = new MenuItem();
        var pin = Command("Закрепить хост", () => { TogglePinnedHost(host); return Task.CompletedTask; });
        var include = Command("Включить хост в журнал", () => { MarkJournalHost(host, true); return Task.CompletedTask; });
        var exclude = Command("Исключить хост из журнала", () => { MarkJournalHost(host, false); return Task.CompletedTask; });
        var menu = new ContextMenu { ItemsSource = new[] { pin, include, exclude, command } };
        menu.Opening += (_, _) =>
        {
            pin.Header = journalConfig.PinnedHosts.Contains(host, StringComparer.OrdinalIgnoreCase) ? "Открепить хост" : "Закрепить хост";
            include.Header = journalConfig.IncludeHosts.Contains(host, StringComparer.OrdinalIgnoreCase)
                ? "Убрать хост из списка включения" : "Включить хост в журнал";
            exclude.Header = journalConfig.ExcludeHosts.Contains(host, StringComparer.OrdinalIgnoreCase)
                ? "Убрать хост из списка исключения" : "Исключить хост из журнала";
            command.Header = session.InspectHosts.Contains(host)
                ? "Выключить просмотр HTTPS для хоста"
                : "Включить просмотр HTTPS для хоста";
        };
        command.Click += (_, _) => Run(() =>
        {
            session.SetInspectHost(host, !session.InspectHosts.Contains(host));
            UpdateHttpsState();
        });
        return menu;
    }

    private async void OpenHttpsCertificates(object? sender, RoutedEventArgs e)
    {
        var certificates = session.Certificates;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var unlock = new Button { Classes = { "tool" } };
        var export = new Button { Content = "Экспортировать открытый сертификат…", Classes = { "tool" } };
        var form = new StackPanel { Width = 460, Spacing = 8 };
        form.Children.Add(status);
        if (certificates.RequiresPassphrase) form.Children.Add(unlock);
        form.Children.Add(export);
        if (OperatingSystem.IsWindows())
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
            status.Text = ready
                ? "Для просмотра HTTPS доверьте открытый сертификат TraceDesk в тестовом клиенте."
                : "Разблокируйте сертификат для просмотра HTTPS. Ключ хранится в зашифрованном виде.";
            UpdateHttpsState();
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
                var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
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
        Refresh();
        await Dialog("Сертификат HTTPS", form);
    }

    private async Task<bool> UnlockHttpsCertificate(Window owner)
    {
        bool create = !session.Certificates.HasStoredAuthority;
        var password = new TextBox { PasswordChar = '●', Watermark = "Пароль сертификата", Classes = { "input" } };
        var confirmation = new TextBox { PasswordChar = '●', Watermark = "Повторите пароль", Classes = { "input" } };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        error.Foreground = Application.Current!.Resources["Error"] as IBrush;
        var form = new StackPanel { Width = 360, Spacing = 8, Children = { password } };
        if (create) form.Children.Add(confirmation);
        form.Children.Add(error);
        string title = create ? "Создать сертификат HTTPS" : "Разблокировать сертификат HTTPS";
        if (!await Dialog(title, form, create ? "Создать" : "Разблокировать", owner, () =>
        {
            string? hint = string.IsNullOrWhiteSpace(password.Text) ? "Введите пароль сертификата." :
                create && password.Text != confirmation.Text ? "Пароли должны совпадать." : null;
            if (hint == null) return true;
            error.Text = hint;
            error.IsVisible = true;
            return false;
        }))
            return false;

        string secret = password.Text!;
        password.Text = confirmation.Text = "";
        await Task.Run(() => session.UnlockCertificates(secret));
        return true;
    }
}
