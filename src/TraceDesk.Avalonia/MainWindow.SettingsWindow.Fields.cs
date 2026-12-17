using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private static NumericUpDown SettingsNumber(string name, int maximum = int.MaxValue) => new()
    {
        Name = name, Classes = { "settingsNumber" }, Minimum = 1, Maximum = maximum,
        ParsingNumberStyle = NumberStyles.Integer, FormatString = "0"
    };

    private static Grid SettingsPair(Control first, Control second, string columns = "*,*")
    {
        var pair = new Grid { ColumnDefinitions = new(columns), RowDefinitions = new("Auto,Auto"), ColumnSpacing = 14 };
        Add(pair, first, 0);
        Add(pair, second, 0, 1);
        pair.SizeChanged += (_, e) =>
        {
            double fontSize = TopLevel.GetTopLevel(pair)?.FontSize ?? 13;
            bool stacked = e.NewSize.Width < Math.Max(440, fontSize * 28);
            if (stacked == (Grid.GetRow(second) == 1)) return;
            pair.RowSpacing = stacked ? 10 : 0;
            pair.ColumnDefinitions = new(stacked ? "*" : columns);
            Grid.SetColumn(second, stacked ? 0 : 1);
            Grid.SetRow(second, stacked ? 1 : 0);
        };
        return pair;
    }

    // NumericUpDown may retain its previous Value while the editor contains invalid text.
    private static bool IsValidSettingsNumber(NumericUpDown field) =>
        field.Value is { } value && value >= 1 && value <= field.Maximum && decimal.Truncate(value) == value &&
        (!field.IsInitialized || int.TryParse(field.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int typed) && typed == value);

    private static bool SettingsNumberChanged(NumericUpDown field, int original) =>
        field.Value != original || !IsValidSettingsNumber(field);

    private static bool ValidateSettingsNumber(NumericUpDown field, string label)
    {
        if (IsValidSettingsNumber(field)) return true;
        Dispatcher.UIThread.Post(() => field.Focus(), DispatcherPriority.Input);
        throw new FormatException($"«{label}» — укажите целое число от 1 до {field.Maximum:N0}.");
    }

    private sealed partial class SettingsWindow
    {
        private readonly NumericUpDown port = SettingsNumber("ProxyPort", 65535);
        private readonly ComboBox network = new() { Name = "NetworkProxyAddress" };
        private readonly TextBlock captureState = Note();
        private readonly TextBlock currentAddress = AddressLabel("SettingsCurrentAddress");
        private readonly TextBlock nextAddress = AddressLabel("SettingsNextAddress");
        private readonly TextBlock unavailable = Note("Этот интерфейс недоступен. Выберите другой адрес для подключения по сети.");
        private readonly NumericUpDown requests = SettingsNumber("JournalLimitRequests");
        private readonly NumericUpDown megabytes = SettingsNumber("JournalLimitMegabytes");
        private const string BodyLimitLabel = "Размер одного тела, МиБ";
        private readonly NumericUpDown bodyMebibytes = SettingsNumber("JournalLimitBodyMebibytes", JournalLimits.MaxBodyMebibytes);
        private readonly TextBlock usage = Note("Проверяем заполнение журнала…");
        private readonly TextBlock limitWarning = Note();
        private string? pendingFolder;
        private bool persistLimits;
        private bool readingUsage;
        private int requestCount;
        private long usedBytes;

        private static TextBlock AddressLabel(string name)
        {
            var value = new TextBlock { Name = name, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            value.Bind(TextBlock.FontFamilyProperty, new DynamicResourceExtension("CodeFont"));
            return value;
        }

        private string? DraftAddress => (network.SelectedItem as NetworkProxyChoice)?.Address;

        private static Grid ConnectionField(string title, Control field)
        {
            AutomationProperties.SetName(field, title);
            field.Classes.Add("connectionField");
            field.HorizontalAlignment = HorizontalAlignment.Stretch;
            field.Margin = new Thickness(0, -9, 0, 0);
            var grid = new Grid { RowDefinitions = new("Auto,Auto"), Classes = { "connectionInput" } };
            Add(grid, field, 1);
            // The port's focus border thickens inside the field. Only tinted selectors
            // need the caption background restricted to the single border line.
            var gap = field is ComboBox
                ? new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 8) }
                : new Border();
            gap.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Surface"));
            var label = new TextBlock
            {
                Text = title, Margin = new Thickness(5, 0), Classes = { "connectionCaption" }, TextWrapping = TextWrapping.Wrap
            };
            var caption = new Panel
            {
                IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(9, 0),
                Children = { gap, label }
            };
            Add(grid, caption, 0);
            return grid;
        }

        private static Control ConnectionValue(string title, string? detail = null)
        {
            var label = new TextBlock
            {
                Text = title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            if (detail == null) return label;
            var hint = new TextBlock { Text = detail, VerticalAlignment = VerticalAlignment.Center, Classes = { "connectionDetail" } };
            DockPanel.SetDock(hint, Dock.Right);
            var row = new DockPanel { HorizontalSpacing = 8, Children = { hint, label } };
            row.SizeChanged += (_, e) =>
            {
                bool stacked = e.NewSize.Width < hint.DesiredSize.Width + label.FontSize * 13 + row.HorizontalSpacing;
                DockPanel.SetDock(hint, stacked ? Dock.Bottom : Dock.Right);
                label.TextWrapping = stacked ? TextWrapping.Wrap : TextWrapping.NoWrap;
            };
            return row;
        }

        private SettingsSection CreateConnectionSection(bool showHelp)
        {
            port.Value = main.settings.Port;
            var addresses = new List<NetworkProxyChoice> { new(null, "Только этот компьютер") };
            try
            {
                addresses.AddRange(NetworkInterface.GetAllNetworkInterfaces()
                    .Where(nic => nic.OperationalStatus == OperationalStatus.Up)
                    .SelectMany(nic => nic.GetIPProperties().UnicastAddresses.Select(item => item.Address)
                        .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                        .Select(ip => new NetworkProxyChoice(ip.ToString(), nic.Name)))
                    .OrderBy(item => item.Label).DistinctBy(item => item.Address));
            }
            catch (NetworkInformationException ex) { unavailable.Text = ex.Message; }
            if (main.settings.NetworkAddress is { } saved && addresses.All(choice => choice.Address != saved))
            {
                unavailable.Tag = saved;
                addresses.Add(new(saved, "Интерфейс недоступен"));
            }
            network.SelectionBoxItemTemplate = new FuncDataTemplate<NetworkProxyChoice>((choice, _) =>
                choice == null ? null : ConnectionValue(choice.Label, choice.Address ?? IPAddress.Loopback.ToString()));
            network.ItemsSource = addresses;
            network.SelectedItem = addresses.First(choice => choice.Address == main.settings.NetworkAddress);
            const string diagnostic = "Диагностика соединений";
            const string protocols = "DNS, TCP, TLS";
            const string diagnosticOption = $"{diagnostic} ({protocols})";
            var timing = new ComboBox
            {
                Name = "CaptureTimingMode",
                ItemsSource = new[] { "Выключены", "Базовые", diagnosticOption },
                SelectionBoxItemTemplate = new FuncDataTemplate<string>((value, _) =>
                    value == diagnosticOption ? ConnectionValue(diagnostic, protocols) : ConnectionValue(value!)),
                SelectedIndex = (int)main.session.Timings
            };
            var networkField = ConnectionField("Доступ по локальной сети", network);
            var portField = ConnectionField("Порт прослушивания", port);
            portField.MinWidth = 158;
            var timingField = ConnectionField("Тайминги новых запросов", timing);
            timingField.HorizontalAlignment = HorizontalAlignment.Left;
            network.SizeChanged += (_, e) => timingField.Width = e.NewSize.Width;
            captureState.FontWeight = FontWeight.SemiBold;
            var copy = IconButton("CopyThin", "Скопировать текущий адрес прокси", async () =>
            {
                if (main.session.Running) await main.CopyText(main.NetworkProxyAddress ?? main.Address);
            }, 20);
            copy.Classes.Add("copyAddress");
            var address = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { currentAddress, copy } };
            address.Bind(IsVisibleProperty, currentAddress.GetObservable(IsVisibleProperty));
            var live = new WrapPanel { ItemSpacing = 12, LineSpacing = 4, Children = { captureState, address } };
            var preview = Panel(new StackPanel { Spacing = 3, Children =
            {
                Note("При следующем запуске прокси"), nextAddress
            }}, "Selection");
            preview.Bind(IsVisibleProperty, nextAddress.GetObservable(IsVisibleProperty));
            var help = Button("Как подключить телефон", () => main.OpenHelp(HelpTopic.Phone));
            help.IsVisible = showHelp;
            help.HorizontalAlignment = HorizontalAlignment.Left;
            unavailable.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Error"));
            var pane = new StackPanel
            {
                Spacing = 13, Children =
                {
                    live, SettingsDivider(),
                    SettingsPair(networkField, portField, "*,Auto"),
                    unavailable, preview, help, SettingsDivider(),
                    timingField, Note("Изменения применятся к новым запросам после сохранения.")
                }
            };
            return new(pane,
                () => SettingsNumberChanged(port, main.settings.Port) || DraftAddress != main.settings.NetworkAddress ||
                    timing.SelectedIndex != (int)main.session.Timings,
                () => ValidateSettingsNumber(port, "Порт прослушивания"),
                () =>
                {
                    var changed = main.settings with
                    {
                        Port = (int)port.Value!.Value, NetworkAddress = DraftAddress, Timings = (TimingMode)timing.SelectedIndex
                    };
                    main.WritePreferences(changed);
                    main.settings = changed;
                    main.session.Timings = changed.Timings;
                    main.UpdateCaptureStatus();
                }, network);
        }

        private void UpdateAddress()
        {
            bool running = main.session.Running;
            string active = main.NetworkProxyAddress ?? main.Address;
            captureState.Text = running ? "●  Прокси активен" : ProxyStopped;
            captureState.Classes.Set("activeProxy", running);
            currentAddress.Text = running ? active : "";
            currentAddress.IsVisible = running;
            unavailable.IsVisible = unavailable.Tag != null && Equals(DraftAddress, unavailable.Tag);
            nextAddress.Text = $"{DraftAddress ?? "127.0.0.1"}:{port.Value:0}";
            nextAddress.IsVisible = !unavailable.IsVisible && IsValidSettingsNumber(port) && (!running || active != nextAddress.Text);
        }

        private static SelectableTextBlock FolderPath(string? path = null)
        {
            var value = new SelectableTextBlock
            {
                Text = path, TextWrapping = TextWrapping.Wrap,
                // Allow a drag to start in the gaps between glyphs and wrapped lines.
                Background = Brushes.Transparent
            };
            value.Bind(SelectableTextBlock.SelectionBrushProperty, new DynamicResourceExtension("Accent"));
            value.Bind(SelectableTextBlock.SelectionForegroundBrushProperty, new DynamicResourceExtension("OnAccent"));
            return value;
        }

        private SettingsSection CreateStorageSection()
        {
            requests.Value = main.session.JournalLimits.Requests;
            megabytes.Value = main.session.JournalLimits.Megabytes;
            bodyMebibytes.Value = main.session.JournalLimits.BodyMebibytes;
            limitWarning.Name = "JournalLimitWarning";
            limitWarning.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Ink"));
            var triangle = new global::Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M12,3 L22,21 H2 Z M12,9 V14 M12,17 V17.4"),
                Width = 17, Height = 17, Stretch = Stretch.Uniform, StrokeThickness = 1.65,
                StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0)
            };
            triangle.Bind(global::Avalonia.Controls.Shapes.Shape.StrokeProperty, new DynamicResourceExtension("Ink"));
            var warningRow = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 10 };
            Add(warningRow, triangle, 0);
            Add(warningRow, limitWarning, 0, 1);
            var warningPanel = Panel(warningRow, "HighlightAmber");
            warningPanel.BorderThickness = default;
            warningPanel.Bind(IsVisibleProperty, limitWarning.GetObservable(IsVisibleProperty));
            var newFolder = FolderPath();
            newFolder.Bind(SelectableTextBlock.ForegroundProperty, new DynamicResourceExtension("Muted"));
            newFolder.IsVisible = false;
            var browse = Button("Выбрать папку…", null);
            var undo = Button("Отменить выбор", () =>
            {
                pendingFolder = null;
                newFolder.IsVisible = false;
                RefreshDraft();
            });
            undo.Bind(IsVisibleProperty, newFolder.GetObservable(IsVisibleProperty));
            browse.Click += async (_, _) =>
            {
                try
                {
                    var start = Directory.Exists(pendingFolder) ? pendingFolder : main.directory;
                    using var location = await StorageProvider.TryGetFolderFromPathAsync(start);
                    var result = await this.OpenFolderPickerAsync(new FolderPickerOpenOptions
                    {
                        Title = "Папка настроек и правил",
                        SuggestedStartLocation = location
                    });
                    using var selected = result.FirstOrDefault();
                    if (selected?.TryGetLocalPath() is not { } path) return;
                    var target = AvaloniaResourceLocation.ValidateTarget(main.profileDirectory, path);
                    pendingFolder = path;
                    newFolder.Text = "После перезапуска TraceDesk — " + target;
                    newFolder.IsVisible = true;
                    error.IsVisible = false;
                    RefreshDraft();
                }
                catch (Exception ex) when (IsEditableError(ex))
                {
                    error.Text = ErrorText(ex);
                    error.IsVisible = true;
                    scroll.Offset = default;
                }
            };
            var pane = new StackPanel { Spacing = 13, Children =
            {
                SettingsHeading("Лимиты журнала"), usage,
                SettingsPair(Field("Количество запросов", requests), Field("Размер журнала, МБ", megabytes)),
                warningPanel,
                SettingsPair(Field(BodyLimitLabel, bodyMebibytes),
                    Note($"От 1 до {JournalLimits.MaxBodyMebibytes} МиБ. Для новых записей лимит действует отдельно на запрос и ответ.")),
                SettingsDivider(), SettingsHeading("Папка настроек и правил"),
                FolderPath(main.directory),
                newFolder, Note("Папка изменится после перезапуска TraceDesk. Журнал останется на месте."),
                new WrapPanel { ItemSpacing = 8, LineSpacing = 6, IsVisible = main.productionProfile, Children = { browse, undo } }
            }};
            return new(pane, () => LimitsChanged() || pendingFolder != null, () =>
            {
                ValidateSettingsNumber(requests, "Количество запросов");
                ValidateSettingsNumber(megabytes, "Размер журнала, МБ");
                ValidateSettingsNumber(bodyMebibytes, BodyLimitLabel);
                if (pendingFolder != null) AvaloniaResourceLocation.ValidateTarget(main.profileDirectory, pendingFolder);
                return true;
            }, () =>
            {
                if (pendingFolder != null) AvaloniaResourceLocation.Select(main.profileDirectory, main.directory, pendingFolder);
            }, requests);
        }

        private bool RetentionChanged() => SettingsNumberChanged(requests, main.session.JournalLimits.Requests) ||
            SettingsNumberChanged(megabytes, main.session.JournalLimits.Megabytes);

        private bool LimitsChanged() => persistLimits || RetentionChanged() ||
            SettingsNumberChanged(bodyMebibytes, main.session.JournalLimits.BodyMebibytes);

        private async void RefreshStorageUsage()
        {
            if (readingUsage) return;
            readingUsage = true;
            try { await ReadStorageUsage(); }
            catch (Exception ex) when (IsEditableError(ex)) { usage.Text = ErrorText(ex); }
            finally { readingUsage = false; }
        }

        private async Task ReadStorageUsage()
        {
            await main.session.IndexReady;
            (requestCount, usedBytes) = await Task.Run(() => (main.session.Recent(0).Count, main.session.ReadJournalStorage().UsedBytes));
            usage.Text = $"Записей в журнале — {requestCount:N0} · Занято {JournalFormat.FormatBytes(usedBytes)}";
            UpdateWarning();
        }

        private void UpdateWarning()
        {
            var excess = requestCount - requests.Value;
            bool over = usedBytes > megabytes.Value * 1_000_000;
            limitWarning.IsVisible = RetentionChanged() && requestCount > 0 && (excess > 0 || over);
            if (!limitWarning.IsVisible) return;
            string amount = excess > 0 ? $"Будет удалено не менее {excess:N0} {(excess % 10 == 1 && excess % 100 != 11 ? "записи" : "записей")}." :
                "При таком ограничении размера часть записей может быть удалена.";
            limitWarning.Text = amount + Environment.NewLine + "Под удаление могут попасть и закреплённые записи.";
        }

        private Task<bool> ConfirmTrim()
        {
            var dialog = new Window
            {
                Title = "Сократить журнал?", CanResize = false, SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var back = Button("Вернуться", () => dialog.Close(false));
            back.IsCancel = true;
            var confirm = Button("Сократить журнал", () => dialog.Close(true));
            confirm.Bind(BackgroundProperty, new DynamicResourceExtension("Error"));
            confirm.Bind(ForegroundProperty, new DynamicResourceExtension("OnAccent"));
            var buttons = Row(back, confirm);
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            dialog.Content = new StackPanel { Margin = new Thickness(18), Width = 380, Spacing = 16, Children =
            {
                Note(limitWarning.Text + " Восстановить их из журнала не получится."), buttons
            }};
            dialog.Opened += (_, _) => back.Focus();
            return WindowChrome.ShowDialog<bool>(dialog, this, "Storage");
        }

        private async Task ApplyJournalLimits(bool confirmed)
        {
            var limits = new JournalLimits((int)requests.Value!.Value, (int)megabytes.Value!.Value, (int)bodyMebibytes.Value!.Value);
            var path = Path.Combine(main.directory, "journal-limits.json");
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool applied;
            try
            {
                applied = await Task.Run(() =>
                {
                    try
                    {
                        File.WriteAllText(temp, JsonSerializer.Serialize(limits));
                        if (main.session.JournalLimits != limits && !main.session.TryConfigureJournal(limits, confirmed)) return false;
                        File.Move(temp, path, overwrite: true);
                        return true;
                    }
                    finally { File.Delete(temp); }
                });
            }
            catch (Exception ex) when (IsEditableError(ex) && main.session.JournalLimits == limits)
            {
                persistLimits = true;
                main.RefreshJournal();
                main.UpdateCounts();
                throw new IOException("Лимиты уже применены. Повторите сохранение для записи настроек. " + ex.Message, ex);
            }
            persistLimits = false;
            if (!applied)
            {
                await ReadStorageUsage();
                throw new InvalidOperationException("Журнал изменился. Проверьте лимиты и сохраните ещё раз.");
            }
            _ = main.RefreshJournalSize();
        }
    }
}
