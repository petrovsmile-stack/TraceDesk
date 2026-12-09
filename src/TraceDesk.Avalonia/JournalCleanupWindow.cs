using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using CalendarIcon = Avalonia.Controls.Shapes.Path;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class JournalCleanupWindow : Window
{
    private readonly TraceSession session;
    private readonly Exchange? anchor;
    private readonly Func<Exchange, bool>? matches;
    private readonly StackPanel form = new() { Spacing = 14 }, anchorInfo, scopeOptions;
    private readonly RadioButton all = Option("Все записи", "CleanupMode");
    private readonly RadioButton before = Option("Записи старше даты и времени", "CleanupMode");
    private readonly RadioButton beforeAnchor = Option("Записи старше выделенной", "CleanupMode");
    private readonly RadioButton outsideFilter = Option("Записи вне текущих фильтров", "CleanupMode");
    private readonly RadioButton current = Option("По текущим фильтрам", "CleanupScope");
    private readonly RadioButton whole = Option("Весь журнал", "CleanupScope");
    private readonly CalendarDatePicker date = new()
    {
        Watermark = "Выберите дату", SelectedDateFormat = CalendarDatePickerFormat.Custom,
        CustomDateFormatString = "dd.MM.yyyy", FirstDayOfWeek = DayOfWeek.Monday,
        Width = 168, MinWidth = 0, MinHeight = 0, HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly TimePicker time = new()
    {
        ClockIdentifier = "24HourClock", UseSeconds = true,
        Width = 148, MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly WrapPanel dateFields;
    private readonly TextBlock summary = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
        pinned = Note(), error = Note(), scopeInfo, outsideFilterInfo,
        wholeJournalWarning = Note("Ни одна запись не подходит под фильтры. Будут удалены все записи журнала на момент подсчёта."),
        previewScope = new() { Name = "CleanupPreviewScope", Classes = { "muted" } };
    private readonly Button cancel = Button("Отмена", null), delete = Button("Удалить", null);
    private CancellationTokenSource? loading;
    private JournalCleanupPreview? preview;
    private bool deleting, closed;

    private static RadioButton Option(string label, string group) =>
        new() { Content = label, GroupName = group, MinHeight = 27, HorizontalAlignment = HorizontalAlignment.Stretch };

    private static TextBlock SectionTitle(string text) => new()
    {
        Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 3)
    };

    private static StackPanel PickerField(string label, TemplatedControl picker)
    {
        AutomationProperties.SetName(picker, label);
        var frame = new Border { Child = picker, Classes = { "cleanupPickerField" } };
        frame.Bind(HeightProperty, new Binding(nameof(TemplatedControl.FontSize))
        {
            Source = picker, Converter = new FuncValueConverter<double, double>(size => Math.Max(34, size + 18))
        });
        return new StackPanel { Spacing = 6, Children = { Note(label), frame } };
    }

    private static void StylePickerButton(Button button, Control content)
    {
        button.Content = content;
        button.FocusAdorner = null;
        button.VerticalAlignment = VerticalAlignment.Stretch;
        button.Template = new FuncControlTemplate<Button>((_, scope) =>
        {
            var presenter = new ContentPresenter
            {
                Name = "PART_ContentPresenter", Background = Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center
            };
            presenter.Bind(ContentPresenter.ContentProperty, new TemplateBinding(ContentControl.ContentProperty), BindingPriority.Template);
            scope.Register(presenter.Name, presenter);
            return presenter;
        });
    }

    internal JournalCleanupWindow(TraceSession session, Exchange? anchor, Func<Exchange, bool>? matches,
        string scope, string restrictions, bool allowOutsideFilter)
    {
        this.session = session;
        this.anchor = anchor;
        this.matches = matches;
        Title = "Выборочная очистка";
        Classes.Add("journalCleanup");
        Width = 400;
        MaxHeight = 600;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        date.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<Border>("Background") is { } background)
            {
                background.Background = Brushes.Transparent;
                background.BorderThickness = default;
            }
            if (e.NameScope.Find<TextBox>("PART_TextBox") is { } input)
            {
                input.IsReadOnly = true;
                input.FocusAdorner = null;
                input.Margin = default;
                input.Padding = new Thickness(9, 0, 0, 0);
                input.VerticalContentAlignment = VerticalAlignment.Center;
                input.Bind(TemplatedControl.ForegroundProperty, new DynamicResourceExtension("Ink"));
                input.MinHeight = 0;
                input.TemplateApplied += (_, inputTemplate) =>
                {
                    if (inputTemplate.NameScope.Find<Border>("PART_BorderElement") is not { } border) return;
                    border.Background = Brushes.Transparent;
                    border.BorderThickness = default;
                };
            }
            if (e.NameScope.Find<Button>("PART_Button") is not { } button) return;
            var icon = new CalendarIcon
            {
                Data = Geometry.Parse("M3,5 H15 V16 H3 Z M3,9 H15 M6,2 V7 M12,2 V7"),
                Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.5,
                StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            icon.Bind(CalendarIcon.StrokeProperty, new DynamicResourceExtension("Muted"));
            StylePickerButton(button, icon);
            button.Width = 32;
            button.Height = double.NaN;
            AutomationProperties.SetName(button, "Открыть календарь");
            ToolTip.SetTip(button, "Открыть календарь");
        };
        time.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<Button>("PART_FlyoutButton") is not { } button) return;
            var value = new TextBlock
            {
                Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                FontFeatures = new FontFeatureCollection { FontFeature.Parse("tnum") }
            };
            value.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Ink"));
            value.Bind(TextBlock.TextProperty, new Binding(nameof(TimePicker.SelectedTime))
            {
                Source = time, Converter = new FuncValueConverter<TimeSpan?, string>(clock => clock?.ToString(@"hh\:mm\:ss") ?? "Выберите время")
            });
            var icon = new IconGlyph { Kind = "Clock", Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Center };
            icon.Bind(IconGlyph.ForegroundProperty, new DynamicResourceExtension("Muted"));
            Grid.SetColumn(icon, 1);
            StylePickerButton(button, new Grid { ColumnDefinitions = new("*,32"), Children = { value, icon } });
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Height = double.NaN;
            button.MinWidth = 0;
            AutomationProperties.SetName(button, "Открыть выбор времени");
            ToolTip.SetTip(button, "Открыть выбор времени");
        };
        var now = DateTime.Now;
        date.SelectedDate = now.Date;
        time.SelectedTime = new TimeSpan(now.Hour, now.Minute, now.Second);
        var optionDetail = new Thickness(28, 1, 0, 3);
        dateFields = new WrapPanel
        {
            ItemSpacing = 10, LineSpacing = 7, Margin = optionDetail, Children = { PickerField("Дата", date), PickerField("Время", time) }
        };
        var anchorLabel = anchor == null ? "" : $"№{anchor.Id} · {anchor.Request.Method} {anchor.Path}";
        var anchorPath = Note(anchorLabel);
        anchorPath.TextWrapping = TextWrapping.NoWrap;
        anchorPath.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(anchorPath, anchorLabel);
        anchorInfo = new StackPanel
        {
            Spacing = 2, Margin = optionDetail, Children =
            {
                anchorPath, Note(anchor == null ? "" : $"{anchor.Started.ToLocalTime():dd.MM.yyyy HH:mm:ss.fff}")
            }
        };
        TextBlock RestrictionInfo()
        {
            var detail = Note(restrictions);
            detail.MaxLines = 3;
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            detail.Margin = optionDetail;
            ToolTip.SetTip(detail, restrictions);
            return detail;
        }
        scopeInfo = RestrictionInfo();
        outsideFilterInfo = RestrictionInfo();
        outsideFilterInfo.IsVisible = wholeJournalWarning.IsVisible = false;
        outsideFilter.IsVisible = allowOutsideFilter && matches != null;
        current.Content = scope;
        current.IsVisible = matches != null;
        current.IsChecked = matches != null;
        whole.IsChecked = matches == null;
        beforeAnchor.IsEnabled = anchor != null;
        (anchor == null ? before : beforeAnchor).IsChecked = true;
        form.Children.Add(new StackPanel { Spacing = 2, Children =
        {
            SectionTitle("Какие записи"), before, dateFields, beforeAnchor,
            new TextBlock { Text = "Выделите одну запись в журнале.", Classes = { "muted" }, IsVisible = anchor == null, Margin = optionDetail },
            anchorInfo, all, outsideFilter, outsideFilterInfo
        } });
        scopeOptions = new StackPanel { Spacing = 2, Children = { SectionTitle("Где удалить"), current, scopeInfo, whole } };
        form.Children.Add(scopeOptions);
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        error.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Error"));
        delete.IsEnabled = false;
        delete.Classes.Add("cleanupDelete");
        cancel.IsCancel = true;
        var buttons = Row(cancel, delete);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var root = new DockPanel { Margin = new Thickness(14) };
        var footer = new StackPanel
        {
            Spacing = 10, Children = { Panel(new StackPanel
                { Spacing = 4, Children = { previewScope, summary, wholeJournalWarning, pinned, error } }), buttons }
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Margin = new Thickness(0, 0, 0, 12), Content = form });
        Content = root;

        foreach (var option in new[] { all, before, beforeAnchor, outsideFilter, current, whole })
            option.IsCheckedChanged += async (_, _) => await Refresh();
        date.SelectedDateChanged += async (_, _) => await Refresh();
        time.SelectedTimeChanged += async (_, _) => await Refresh();
        Opened += async (_, _) => { cancel.Focus(); await Refresh(); };
        cancel.Click += (_, _) => Close();
        delete.Click += async (_, _) => await Delete();
        Closing += (_, e) => e.Cancel = deleting;
        Closed += (_, _) => { closed = true; loading?.Cancel(); };
    }

    private async Task Refresh(string message = "")
    {
        loading?.Cancel();
        preview = null;
        delete.IsEnabled = false;
        bool outside = outsideFilter.IsChecked == true;
        dateFields.IsVisible = before.IsChecked == true;
        anchorInfo.IsVisible = beforeAnchor.IsChecked == true;
        scopeOptions.IsVisible = !outside;
        scopeInfo.IsVisible = current.IsChecked == true && !string.IsNullOrWhiteSpace(scopeInfo.Text);
        outsideFilterInfo.IsVisible = outside;
        previewScope.Text = (outside ? outsideFilter : current.IsChecked == true ? current : whole).Content as string;
        wholeJournalWarning.IsVisible = false;
        pinned.IsVisible = false;
        ShowError(message);
        DateTimeOffset? cutoff = anchorInfo.IsVisible ? anchor?.Started : null;
        if (dateFields.IsVisible)
        {
            if (date.SelectedDate is not { } day || time.SelectedTime is not { } clock)
            {
                summary.Text = "Выберите дату и время.";
                return;
            }
            if (!JournalCleanupPreview.TryCreateLocalCutoff(day.Date + clock, out var selected))
            {
                summary.Text = "Укажите однозначные локальные дату и время.";
                return;
            }
            cutoff = selected;
        }
        using var operation = new CancellationTokenSource();
        loading = operation;
        summary.Text = "Подсчёт записей…";
        try
        {
            var result = outside
                ? await JournalCleanupPreview.PrepareOutsideFilterAsync(session, matches!, operation.Token)
                : await JournalCleanupPreview.PrepareAsync(session, cutoff, current.IsChecked == true ? matches : null, operation.Token);
            if (operation.IsCancellationRequested || closed) return;
            preview = result;
            summary.Text = result.Ids.Length == 0 ? "Нет записей для удаления" : $"Будет удалено: {result.Ids.Length:N0}";
            wholeJournalWarning.IsVisible = outside && result.IncludesEntireJournal;
            pinned.IsVisible = result.PinnedCount != 0;
            pinned.Text = $"В том числе закреплённых: {result.PinnedCount:N0}";
            delete.IsEnabled = result.Ids.Length > 0;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (operation.IsCancellationRequested || closed) return;
            summary.Text = "Не удалось подсчитать записи.";
            ShowError(ex.Message);
        }
        finally { if (ReferenceEquals(loading, operation)) loading = null; }
    }

    private void ShowError(string message)
    {
        error.Text = message;
        error.IsVisible = message.Length != 0;
    }

    private async Task Delete()
    {
        if (deleting || preview is not { Ids.Length: > 0 } selected) return;
        deleting = true;
        form.IsEnabled = cancel.IsEnabled = delete.IsEnabled = false;
        summary.Text = "Удаление записей…";
        try
        {
            int count = await Task.Run(() => session.RemoveJournalEntries(selected.Ids));
            deleting = false;
            Close(count);
        }
        catch (Exception ex)
        {
            deleting = false;
            form.IsEnabled = cancel.IsEnabled = true;
            await Refresh(ex.Message);
        }
    }
}
