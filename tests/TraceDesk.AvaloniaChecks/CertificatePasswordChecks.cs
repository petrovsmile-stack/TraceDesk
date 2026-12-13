using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class CertificatePasswordChecks
{
    internal static void Run(Action<Func<bool>> wait, string? shots)
    {
        var temp = Directory.CreateTempSubdirectory("tracedesk-keyring-");
        var owner = new MainWindow(temp.FullName, null);
        var app = (App)Application.Current!;
        string original = app.CurrentThemeKey;
        try
        {
            owner.Show();
            Verify();
        }
        finally
        {
            app.ApplyTheme(original);
            owner.Close();
            wait(() => !owner.IsVisible);
            temp.Delete(true);
        }

        static void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
        }
        Window Dialog(string title)
        {
            wait(() => owner.OwnedWindows.Any(w => w.Title == title));
            return owner.OwnedWindows.Single(w => w.Title == title);
        }
        static void Click(Window window, string label) =>
            window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, label))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static CheckBox Remember(Window dialog) =>
            dialog.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "RememberCertificatePassword");
        static TextBox Password(Window dialog) =>
            dialog.GetVisualDescendants().OfType<TextBox>().Single(b => b.Watermark == "Пароль сертификата");
        bool Finish(Task<bool> result)
        {
            wait(() => result.IsCompleted);
            return result.GetAwaiter().GetResult();
        }

        void Verify()
        {
            string directory = temp.CreateSubdirectory("keys").FullName;
            string password = "пароль🗝" + Guid.NewGuid().ToString("N");
            string idPath = Path.Combine(directory, "https-keyring-id.txt");
            const string title = "Разблокировать сертификат HTTPS";
            var secrets = new Dictionary<string, string>();
            int reads = 0, writes = 0;
            bool offline = false;
            CertificatePasswordStore Store(string path) => CertificatePasswordStore.Linux(path, id =>
            {
                reads++;
                if (offline) throw new IOException("Unavailable");
                return secrets.GetValueOrDefault(id);
            }, (id, value) =>
            {
                if (offline) throw new IOException("Unavailable");
                writes++;
                secrets[id] = value;
            });
            Task<bool> Open(Certificates cert, bool capture = true) => owner.RequestCertificateUnlock(
                owner, cert, value => cert.Unlock(value), Store(directory), capture);

            using (var cert = new Certificates(directory, true))
            {
                var result = Open(cert, false);
                var dialog = Dialog("Создать сертификат HTTPS");
                Check(Remember(dialog).IsChecked == false, "Saving must be opt-in");
                foreach (var input in dialog.GetVisualDescendants().OfType<TextBox>()) input.Text = password;
                Click(dialog, "Создать");
                Check(Finish(result) && cert.IsReady && !File.Exists(idPath) && writes == 0, "Session only");
            }
            using (var cert = new Certificates(directory, true))
            {
                var result = Open(cert);
                var dialog = Dialog(title);
                Check(reads == 0 && Remember(dialog).IsChecked == false, "No keyring access before opt-in");
                Remember(dialog).IsChecked = true;
                Password(dialog).Text = "incorrect";
                Click(dialog, "Разблокировать");
                dialog = Dialog(title);
                Check(writes == 0 && !cert.IsReady && !File.Exists(idPath), "Do not remember wrong passwords");
                Remember(dialog).IsChecked = true;
                Click(dialog, "Начать без расшифровки HTTPS");
                Check(Finish(result) && !cert.IsReady && writes == 0, "Skip does not write");

                result = Open(cert);
                dialog = Dialog(title);
                Password(dialog).Text = password;
                offline = true;
                Remember(dialog).IsChecked = true;
                Click(dialog, "Разблокировать");
                Click(Dialog("Пароль не сохранён"), "Закрыть");
                Check(Finish(result) && cert.IsReady && !File.Exists(idPath), "Unlock survives a failed save");
            }
            offline = false;
            using (var cert = new Certificates(directory, true))
            {
                var result = Open(cert);
                var dialog = Dialog(title);
                Password(dialog).Text = password;
                Password(dialog).Focus();
                dialog.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                dialog.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                Check(Remember(dialog).IsFocused, "Tab reaches the password option");
                dialog.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                dialog.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                Check(Remember(dialog).IsChecked == true, "Space toggles the password option");
                if (shots != null)
                {
                    Directory.CreateDirectory(shots);
                    foreach (string theme in new[] { "Paper", "Midnight", "Harbor" })
                    {
                        app.ApplyTheme(theme);
                        using var image = dialog.CaptureRenderedFrame()!;
                        image.Save(Path.Combine(shots, theme + ".png"));
                    }
                }
                Click(dialog, "Разблокировать");
                Check(Finish(result) && cert.IsReady && writes == 1, "Save after successful unlock");
            }
            string id = File.ReadAllText(idPath);
            Check(Guid.TryParseExact(id, "N", out _) && secrets[id] == password, "Opaque lookup identifier");
            Check(!Directory.GetFiles(directory).Any(f => File.ReadAllText(f).Contains(password)), "No plaintext in profile");
            Check(Store(temp.CreateSubdirectory("other").FullName).Read() == null && reads == 0, "Separate profiles");
            using (var cert = new Certificates(directory, true))
            {
                Check(Finish(Open(cert)) && cert.IsReady && reads == 1 && writes == 1, "Automatic unlock after restart");
                Check(Finish(Open(cert)) && reads == 1, "No repeat lookup in this session");
            }
            using (var cert = new Certificates(directory, true))
            {
                offline = true;
                var result = Open(cert);
                Click(Dialog(title), "Отмена");
                Check(!Finish(result) && !cert.IsReady && writes == 1, "Unavailable keyring allows cancel");
                offline = false;
                secrets[id] = "outdated";
                result = Open(cert);
                var dialog = Dialog(title);
                Check(string.IsNullOrEmpty(Password(dialog).Text), "Never display the saved secret");
                Password(dialog).Text = password;
                Remember(dialog).IsChecked = true;
                Click(dialog, "Разблокировать");
                Check(Finish(result) && cert.IsReady && secrets.Count == 1 && secrets[id] == password, "Update stale entry");
            }
            Console.WriteLine("PASS  Linux certificate password: opt-in, keyboard, encrypted profile, restart, cancellation, fallback, replacement");
        }
    }
}
