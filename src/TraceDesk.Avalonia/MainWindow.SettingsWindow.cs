using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private sealed record SettingsSection(Control Content, Func<bool> IsDirty, Func<bool> Validate,
        Action Save, Control? InitialFocus = null);

    private SettingsWindow? settingsWindow;
    private SettingsPage lastSettingsPage = SettingsPage.Connection;

    private async Task ShowSettingsWindow(SettingsPage page, Window? owner = null)
    {
        if (settingsWindow is { IsVisible: true } open)
        {
            open.Activate();
            open.Navigate(page);
            return;
        }
        var dialog = new SettingsWindow(this, page, owner == null);
        settingsWindow = dialog;
        try { await WindowChrome.ShowDialog(dialog, owner ?? this, "Settings"); }
        finally { if (settingsWindow == dialog) settingsWindow = null; }
    }

    private static TextBlock SettingsHeading(string text)
    {
        var label = Label(text);
        label.FontWeight = FontWeight.SemiBold;
        label.TextWrapping = TextWrapping.Wrap;
        label.Bind(TextBlock.FontSizeProperty, new DynamicResourceExtension("SourceHeadingSize"));
        return label;
    }

    private static Border SettingsDivider()
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, 3) };
        line.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Line"));
        return line;
    }

    private sealed partial class SettingsWindow : Window
    {
        private sealed record Page(string Title, SettingsSection Section, Button Button,
            ComboBoxItem Choice, Border Marker, Border Stripe);

        private readonly MainWindow main;
        private readonly Dictionary<SettingsPage, Page> pages = [];
        private readonly StackPanel navigation = new() { Spacing = 4 };
        private readonly ComboBox picker = new()
        {
            Name = "SettingsPagePicker", Margin = new Thickness(14, 10, 14, 0), IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        private readonly TextBlock heading = new() { FontSize = 21, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock error = Note();
        private readonly TextBlock status = Note();
        private readonly ContentControl sectionHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        private readonly ScrollViewer scroll = new() { Name = "SettingsScroll", HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        private readonly Button save = Button("Сохранить", null, primary: true);
        private SettingsPage current;
        private bool saving;
        private bool initialized;

        internal SettingsWindow(MainWindow main, SettingsPage page, bool showHelp)
        {
            this.main = main;
            Title = "Настройки";
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Width = 820;
            Height = 570;
            MinWidth = 420;
            MinHeight = 310;
            AutomationProperties.SetName(picker, "Раздел настроек");
            AddPage(SettingsPage.Connection, "Подключение", "Hosts", CreateConnectionSection(showHelp));
            AddPage(SettingsPage.Journal, "Журнал", "Journal", main.CreateJournalSettingsSection(RefreshDraft));
            AddPage(SettingsPage.Appearance, "Оформление", "Palette", CreateAppearanceSection());
            AddPage(SettingsPage.Storage, "Хранение", "Storage", CreateStorageSection());
            AddPage(SettingsPage.Https, "HTTPS", "Lock", main.CreateHttpsSettingsSection(this));
            AddPage(SettingsPage.Shortcuts, "Горячие клавиши", "Keyboard", main.CreateShortcutsSettingsSection(RefreshDraft));
            AddPage(SettingsPage.Mcp, "Доступ MCP", "Connect", main.CreateMcpSettingsSection());
            if (main.mcpService == null) DisableMcp();

            var side = new Border
            {
                Width = 196, Padding = new Thickness(8, 14), BorderThickness = new Thickness(0, 0, 1, 0),
                Child = new ScrollViewer { Content = navigation, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
            };
            side.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Side"));
            side.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Line"));
            DockPanel.SetDock(side, Dock.Left);
            error.IsVisible = false;
            error.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Error"));
            scroll.Content = new StackPanel
            {
                Margin = new Thickness(24, 18, 24, 22), Spacing = 15, Children = { heading, error, sectionHost }
            };
            var body = new DockPanel { Children = { side, scroll } };
            var cancel = Button("Отмена", Close);
            cancel.IsCancel = true;
            save.IsDefault = true;
            save.MinWidth = cancel.MinWidth = 92;
            save.Click += SaveSettings;
            var footer = new Border
            {
                Padding = new Thickness(14, 11), BorderThickness = new Thickness(0, 1, 0, 0),
                Child = Footer(status, cancel, save)
            };
            footer.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Line"));
            var root = new Grid { RowDefinitions = new("Auto,*,Auto") };
            root.Bind(Grid.BackgroundProperty, new DynamicResourceExtension("Surface"));
            Add(root, picker, 0);
            Add(root, body, 1);
            Add(root, footer, 2);
            root.SizeChanged += (_, e) =>
            {
                bool compact = e.NewSize.Width < Math.Max(660, FontSize * 42);
                side.IsVisible = !compact;
                picker.IsVisible = compact;
                heading.IsVisible = !compact;
                status.IsVisible = e.NewSize.Width > Math.Max(430, FontSize * 27);
            };
            Content = root;
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedItem is ComboBoxItem { Tag: SettingsPage selected } && selected != current)
                    Navigate(selected);
            };
            // TextChanging fires before NumericUpDown has copied the editor's text.
            // Invalid input changes Text without raising ValueChanged.
            sectionHost.AddHandler(TextBox.TextChangedEvent, (_, _) => RefreshDraft(), handledEventsToo: true);
            sectionHost.AddHandler(SelectingItemsControl.SelectionChangedEvent, (_, _) => RefreshDraft(), handledEventsToo: true);
            sectionHost.AddHandler(ToggleButton.IsCheckedChangedEvent, (_, _) => RefreshDraft(), handledEventsToo: true);
            sectionHost.AddHandler(NumericUpDown.ValueChangedEvent, (_, _) => RefreshDraft(), handledEventsToo: true);
            Closing += (_, e) => { if (saving) e.Cancel = true; };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (_, _) =>
            {
                if (saving) return;
                if (current == SettingsPage.Connection) UpdateAddress();
                if (current == SettingsPage.Storage) RefreshStorageUsage();
            };
            Opened += (_, _) => timer.Start();
            Closed += (_, _) =>
            {
                timer.Stop();
                main.EndToolbarPreview();
            };
            initialized = true;
            Navigate(page);
        }

        private void AddPage(SettingsPage key, string title, string icon, SettingsSection section)
        {
            var stripe = new Border { Width = 3, Height = 19, CornerRadius = new CornerRadius(2) };
            var marker = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3) };
            foreach (var border in new[] { marker, stripe })
                border.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Accent"));
            var label = Label(title);
            label.TextWrapping = TextWrapping.Wrap;
            var row = new Grid { ColumnDefinitions = new("3,16,*,6"), ColumnSpacing = 8 };
            Add(row, stripe, 0);
            Add(row, new IconGlyph { Kind = icon }, 0, 1);
            Add(row, label, 0, 2);
            Add(row, marker, 0, 3);
            var button = Button(title, () => Navigate(key));
            button.Name = "Settings" + key;
            button.Classes.Add("workspaceTab");
            button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(0, 8, 8, 8);
            button.MinHeight = 37;
            button.Content = row;
            AutomationProperties.SetName(button, title);
            var choice = new ComboBoxItem { Content = title, Tag = key };
            pages.Add(key, new(title, section, button, choice, marker, stripe));
            navigation.Children.Add(button);
            picker.Items.Add(choice);
        }

        internal void DisableMcp()
        {
            var mcp = pages[SettingsPage.Mcp];
            mcp.Button.IsEnabled = mcp.Choice.IsEnabled = mcp.Section.Content.IsEnabled = false;
            if (current == SettingsPage.Mcp) Navigate(SettingsPage.Connection);
            else RefreshDraft();
        }

        internal void Navigate(SettingsPage key, bool focus = true)
        {
            if (saving) return;
            if (!pages[key].Button.IsEnabled) key = SettingsPage.Connection;
            main.lastSettingsPage = current = key;
            var page = pages[key];
            picker.SelectedItem = page.Choice;
            foreach (var item in pages.Values)
            {
                item.Button.Classes.Set("current", item == page);
                item.Stripe.IsVisible = item == page;
            }
            heading.Text = page.Title;
            error.IsVisible = false;
            sectionHost.Content = page.Section.Content;
            scroll.Offset = default;
            RefreshDraft();
            if (key == SettingsPage.Storage) RefreshStorageUsage();
            var target = page.Section.InitialFocus;
            if (focus && target != null) Dispatcher.UIThread.Post(() =>
            {
                if (current == key && target.IsEffectivelyVisible) target.Focus();
            }, DispatcherPriority.Loaded);
        }

        private void RefreshDraft()
        {
            if (!initialized || saving) return;
            bool dirty = false;
            foreach (var page in pages.Values)
            {
                bool changed = page.Button.IsEnabled && page.Section.IsDirty();
                dirty |= changed;
                if (page.Marker.IsVisible == changed) continue;
                page.Marker.IsVisible = changed;
                page.Choice.Content = changed ? page.Title + "  •" : page.Title;
                AutomationProperties.SetHelpText(page.Button, changed ? "Есть несохранённые изменения" : "");
            }
            save.IsEnabled = dirty;
            status.Text = dirty ? "Есть несохранённые изменения" : "";
            if (current == SettingsPage.Connection) UpdateAddress();
            if (current == SettingsPage.Storage) UpdateWarning();
        }

        private async void SaveSettings(object? sender, RoutedEventArgs e)
        {
            if (saving || !save.IsEnabled) return;
            var target = current;
            try
            {
                foreach (var (key, page) in pages)
                {
                    if (!page.Button.IsEnabled || !page.Section.IsDirty()) continue;
                    target = key;
                    if (page.Section.Validate()) continue;
                    if (current != key) Navigate(key, focus: false);
                    return;
                }
                saving = true;
                IsEnabled = false;
                status.Text = "Сохраняем…";
                bool success = false;
                var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                main.pendingDialogSave = finished.Task;
                try
                {
                    success = await Commit();
                }
                finally
                {
                    main.pendingDialogSave = null;
                    finished.SetResult(success);
                    IsEnabled = true;
                    saving = false;
                    RefreshDraft();
                }
                if (success) Close();
                else Navigate(SettingsPage.Storage);
            }
            catch (Exception ex) when (IsEditableError(ex))
            {
                if (current != target) Navigate(target, focus: false);
                error.Text = ErrorText(ex);
                error.IsVisible = true;
                scroll.Offset = default;
            }

            async Task<bool> Commit()
            {
                target = SettingsPage.Storage;
                bool confirmed = false;
                if (RetentionChanged())
                {
                    await ReadStorageUsage();
                    if (limitWarning.IsVisible)
                    {
                        IsEnabled = true;
                        confirmed = await ConfirmTrim();
                        IsEnabled = false;
                        if (!confirmed) return false;
                    }
                }
                foreach (var (key, page) in pages)
                {
                    if (key == SettingsPage.Mcp || !page.Section.IsDirty()) continue;
                    target = key;
                    page.Section.Save();
                }
                // Finish all validation and other writes before the potentially irreversible trim.
                target = SettingsPage.Storage;
                if (LimitsChanged()) await ApplyJournalLimits(confirmed);
                target = SettingsPage.Mcp;
                var mcp = pages[target];
                if (mcp.Button.IsEnabled && mcp.Section.IsDirty()) mcp.Section.Save();
                main.RefreshJournal();
                main.UpdateCounts();
                main.UpdateCaptureStatus();
                var messages = new List<string>();
                if (main.session.Running && (main.session.Port != main.settings.Port ||
                    main.session.NetworkAddress?.ToString() != main.settings.NetworkAddress))
                    messages.Add("Настройки подключения вступят в силу при следующем запуске прокси.");
                if (pendingFolder != null) messages.Add("Папка ресурсов изменится после перезапуска TraceDesk.");
                if (messages.Count > 0) main.Feedback.Text = string.Join(" ", messages);
                return true;
            }
        }
    }
}
