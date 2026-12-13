using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class BrowserTrustChecks
{
    internal sealed class Store(BrowserTrustStore kind) : IBrowserTrust
    {
        public BrowserTrustStore Kind => kind;
        public string Location => kind == BrowserTrustStore.MacKeychain ? "Связка ключей macOS по умолчанию" : "/home/test/.local/share/pki/nssdb";
        internal BrowserTrustState State;
        internal bool Unavailable;
        internal int Writes;
        internal byte[]? Certificate;

        public BrowserTrustState Read(byte[] certificate) => Unavailable ? throw new DllNotFoundException() : State;
        public void Change(byte[] certificate, bool install)
        {
            Writes++;
            Certificate = certificate;
            State = install ? BrowserTrustState.Installed : BrowserTrustState.Missing;
        }
    }

    internal static void Run(MainWindow owner, TraceSession session, Store store, Action<Func<bool>> wait, string? shots)
    {
        static void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
        }
        static T Get<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(x => x.Name == name);
        static void Click(Button button)
        {
            Check(button.IsEffectivelyEnabled && button.IsEffectivelyVisible, $"Unavailable: {button.Name}");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static void Press(Window window, string title) =>
            Click(window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, title)));
        void Capture(Window window, string name)
        {
            if (shots == null) return;
            Directory.CreateDirectory(shots);
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(shots, name + ".png"));
        }

        bool mac = store.Kind == BrowserTrustStore.MacKeychain;
        string missing = mac ? "Доверие в macOS не установлено." : "Доверие в NSS не установлено.";
        string installed = mac ? "Доверие для HTTPS в macOS установлено." : "Доверие в NSS установлено.";
        string unavailable = mac ? "Связке ключей" : "libnss3";
        if (session.Certificates.RequiresPassphrase) session.UnlockCertificates(Guid.NewGuid().ToString("N"));
        var settings = SettingsChecks.Open(owner, "SettingsHttps");
        var summary = Get<TextBlock>(settings, "HttpsCertificateStatus");
        wait(() => summary.Text == missing);
        Click(Get<Button>(settings, "ManageHttpsCertificate"));
        var dialog = settings.OwnedWindows.Single(w => w.Title == "Сертификат HTTPS");
        var action = Get<Button>(dialog, "ChangeBrowserTrust");
        var status = Get<TextBlock>(dialog, "BrowserTrustStatus");
        wait(() => action.IsEffectivelyEnabled && status.Text == summary.Text);
        Check(Equals(action.Content, mac ? "Установить доверие для HTTPS" : "Установить доверие для браузеров"),
            "Installation button matches platform");
        var app = (App)Application.Current!;
        string initial = app.CurrentThemeKey;
        foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
        {
            app.ApplyTheme(theme);
            action.Focus(NavigationMethod.Tab);
            Capture(dialog, "cert-" + theme);
        }
        app.ApplyTheme(initial);
        Click(action);
        var confirm = dialog.OwnedWindows.Single();
        Check(confirm.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text?.Contains(store.Location) == true) &&
            confirm.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text?.Contains("SHA-256") == true),
            "Confirmation identifies the database and certificate");
        Capture(confirm, "confirm");
        Press(confirm, "Отмена");
        wait(() => action.IsEffectivelyEnabled);
        Check(store.Writes == 0, "Opening and cancelling do not write trust");
        Click(action);
        Press(dialog.OwnedWindows.Single(), "Установить доверие");
        wait(() => action.IsEffectivelyEnabled && status.Text == installed);
        Check(store.Writes == 1 && session.Certificates.Root.RawData.SequenceEqual(store.Certificate!),
            "Only the unlocked public certificate is passed to the store");
        Capture(dialog, "installed");
        Press(dialog, "Закрыть");
        wait(() => summary.Text == installed);
        Click(Get<Button>(settings, "ManageHttpsCertificate"));
        dialog = settings.OwnedWindows.Single(w => w.Title == "Сертификат HTTPS");
        action = Get<Button>(dialog, "ChangeBrowserTrust");
        status = Get<TextBlock>(dialog, "BrowserTrustStatus");
        var refresh = Get<Button>(dialog, "RefreshBrowserTrust");
        wait(() => action.IsEffectivelyEnabled && Equals(action.Content, "Удалить доверие к сертификату TraceDesk"));
        Click(action);
        Press(dialog.OwnedWindows.Single(), "Удалить доверие");
        wait(() => action.IsEffectivelyEnabled && status.Text == missing);
        Check(store.Writes == 2, "Confirmed removal");
        store.State = BrowserTrustState.External;
        Click(refresh);
        wait(() => refresh.IsEffectivelyEnabled);
        Check(!action.IsVisible && status.Text!.Contains("вне TraceDesk"), "Do not remove external trust");
        store.Unavailable = true;
        Click(refresh);
        wait(() => refresh.IsEffectivelyEnabled);
        Check(!action.IsVisible && status.Text!.Contains(unavailable) &&
            dialog.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Экспортировать открытый сертификат…") && b.IsEffectivelyEnabled),
            "Manual export remains available without NSS");
        Capture(dialog, "unavailable");
        Press(dialog, "Закрыть");
        wait(() => settings.IsEnabled && summary.Text!.Contains(unavailable));
        Press(settings, "Отмена");
        wait(() => !settings.IsVisible);
        Console.WriteLine($"PASS  {store.Kind} confirmation, cancellation, status, removal and manual fallback");
    }
}
